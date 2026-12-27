using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using YACMan.Abstractions.Secrets;

namespace YACMan.Secrets.Certificate;

public sealed class CertificateSecretProtector : ISecretProtector
{
    public const string ProviderId = "certificate-rsa-oaep-aesgcm-v1";

    private static ReadOnlySpan<byte> Magic => "YACMCERT"u8;
    private const byte Version = 1;
    private const byte Suite = 1;
    private const int KeySize = 32;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int FixedMetadataSize = 8 + 1 + 1 + 2 + NonceSize + 4;
    private const int MinimumThumbprintLength = 40;
    private const int MaximumThumbprintLength = 128;
    private const int MaximumWrappedKeyLength = 16 * 1024;
    private const int MaximumPlaintextLength = 64 * 1024 * 1024;

    private readonly Func<string, X509Certificate2?> _certificateResolver;

    public CertificateSecretProtector()
        : this(ResolveCurrentUserCertificate)
    {
    }

    // The resolver must return an owned certificate; this class disposes it after each operation.
    public CertificateSecretProtector(Func<string, X509Certificate2?> certificateResolver)
    {
        _certificateResolver = certificateResolver ?? throw new ArgumentNullException(nameof(certificateResolver));
    }

    public string Id => ProviderId;
    public string DisplayName => "Certificate";
    public bool RequiresConfiguration => true;
    public Type ConfigurationType => typeof(CertificateProtectionConfiguration);

    public void ValidateConfiguration(CertificateProtectionConfiguration configuration)
    {
        byte[] sample = RandomNumberGenerator.GetBytes(KeySize);
        byte[]? encrypted = null;
        byte[]? decrypted = null;
        try
        {
            encrypted = Protect(sample, configuration);
            decrypted = Unprotect(encrypted, configuration);
            if (!CryptographicOperations.FixedTimeEquals(sample, decrypted))
            {
                throw new SecretProtectionException("The certificate could not restore the test data.");
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(sample);
            if (encrypted is not null)
            {
                CryptographicOperations.ZeroMemory(encrypted);
            }
            if (decrypted is not null)
            {
                CryptographicOperations.ZeroMemory(decrypted);
            }
        }
    }

    public byte[] Protect<TConfiguration>(ReadOnlySpan<byte> plaintext, TConfiguration configuration)
    {
        string thumbprint = GetConfiguredThumbprint(configuration);
        if (plaintext.Length > MaximumPlaintextLength)
        {
            throw new SecretProtectionException("The secret is too large to protect.");
        }

        using X509Certificate2 certificate = ResolveCertificate(thumbprint);
        using RSA rsa = GetRequiredPublicKey(certificate);
        using RSA privateKey = GetRequiredPrivateKey(certificate);

        byte[] key = RandomNumberGenerator.GetBytes(KeySize);
        byte[]? wrappedKey = null;
        byte[]? envelope = null;
        try
        {
            wrappedKey = rsa.Encrypt(key, RSAEncryptionPadding.OaepSHA256);
            if (wrappedKey.Length is < 1 or > MaximumWrappedKeyLength)
            {
                throw new SecretProtectionException("The certificate produced an unsupported wrapped key length.");
            }

            int metadataLength = checked(FixedMetadataSize + wrappedKey.Length);
            int totalLength = checked(metadataLength + plaintext.Length + TagSize);
            envelope = new byte[totalLength];
            WriteMetadata(envelope, wrappedKey, plaintext.Length);

            int ciphertextOffset = metadataLength;
            using AesGcm aes = new(key, TagSize);
            aes.Encrypt(
                envelope.AsSpan(metadataLength - NonceSize - sizeof(uint), NonceSize),
                plaintext,
                envelope.AsSpan(ciphertextOffset, plaintext.Length),
                envelope.AsSpan(ciphertextOffset + plaintext.Length, TagSize),
                envelope.AsSpan(0, metadataLength));

            byte[] result = envelope;
            envelope = null;
            return result;
        }
        catch (SecretProtectionException)
        {
            throw;
        }
        catch (Exception exception) when (IsProtectionFailure(exception))
        {
            throw new SecretProtectionException("The secret could not be protected with the configured certificate.", exception);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            if (wrappedKey is not null)
            {
                CryptographicOperations.ZeroMemory(wrappedKey);
            }

            if (envelope is not null)
            {
                CryptographicOperations.ZeroMemory(envelope);
            }
        }
    }

    public byte[] Unprotect<TConfiguration>(ReadOnlySpan<byte> ciphertext, TConfiguration configuration)
    {
        string thumbprint = GetConfiguredThumbprint(configuration);
        ParsedEnvelope parsed = ParseEnvelope(ciphertext);
        using X509Certificate2 certificate = ResolveCertificate(thumbprint);
        using RSA rsa = GetRequiredPrivateKey(certificate);

        byte[]? key = null;
        byte[]? plaintext = null;
        try
        {
            if (parsed.WrappedKey.Length != rsa.KeySize / 8)
            {
                throw new SecretProtectionException("The secret envelope's wrapped key does not match the certificate key size.");
            }

            try
            {
                key = rsa.Decrypt(parsed.WrappedKey, RSAEncryptionPadding.OaepSHA256);
            }
            catch (Exception exception) when (IsProtectionFailure(exception))
            {
                throw new SecretProtectionException("The certificate's private key could not decrypt the secret's encryption key. The certificate may be different, inaccessible, or incompatible.", exception);
            }
            if (key.Length != KeySize)
            {
                throw new SecretProtectionException("The secret envelope contains an invalid encryption key.");
            }

            plaintext = new byte[parsed.Ciphertext.Length];
            using AesGcm aes = new(key, TagSize);
            try
            {
                aes.Decrypt(parsed.Nonce, parsed.Ciphertext, parsed.Tag, plaintext, parsed.Metadata);
            }
            catch (AuthenticationTagMismatchException exception)
            {
                throw new SecretProtectionException("The secret's integrity check failed. The saved encrypted data may be damaged.", exception);
            }

            byte[] result = plaintext;
            plaintext = null;
            return result;
        }
        catch (SecretProtectionException)
        {
            throw;
        }
        catch (Exception exception) when (IsProtectionFailure(exception))
        {
            throw new SecretProtectionException("The secret envelope could not be decrypted or authenticated.", exception);
        }
        finally
        {
            if (key is not null)
            {
                CryptographicOperations.ZeroMemory(key);
            }

            if (plaintext is not null)
            {
                CryptographicOperations.ZeroMemory(plaintext);
            }
        }
    }

    private static string GetConfiguredThumbprint<TConfiguration>(TConfiguration configuration)
    {
        if (configuration is not CertificateProtectionConfiguration certificateConfiguration)
        {
            throw new SecretProtectionException("A certificate protection configuration is required.");
        }

        return NormalizeThumbprint(certificateConfiguration.Thumbprint);
    }

    private X509Certificate2 ResolveCertificate(string expectedThumbprint)
    {
        X509Certificate2? certificate;
        try
        {
            certificate = _certificateResolver(expectedThumbprint);
        }
        catch (Exception exception) when (IsProtectionFailure(exception))
        {
            throw new SecretProtectionException("The configured certificate could not be opened.", exception);
        }

        if (certificate is null)
        {
            throw new SecretProtectionException("The configured certificate was not found in the current user's personal certificate store.");
        }

        string? actualThumbprint;
        try
        {
            actualThumbprint = certificate.Thumbprint;
        }
        catch (Exception exception) when (IsProtectionFailure(exception))
        {
            certificate.Dispose();
            throw new SecretProtectionException("The configured certificate could not be read.", exception);
        }

        try
        {
            if (actualThumbprint is null || !string.Equals(NormalizeThumbprint(actualThumbprint), expectedThumbprint, StringComparison.Ordinal))
            {
                throw new SecretProtectionException("The certificate resolver returned a certificate with a different thumbprint.");
            }

            return certificate;
        }
        catch
        {
            certificate.Dispose();
            throw;
        }
    }

    private static RSA GetRequiredPublicKey(X509Certificate2 certificate)
    {
        try
        {
            return certificate.GetRSAPublicKey()
                ?? throw new SecretProtectionException("The configured certificate does not contain an RSA public key.");
        }
        catch (SecretProtectionException)
        {
            throw;
        }
        catch (Exception exception) when (IsProtectionFailure(exception))
        {
            throw new SecretProtectionException("The configured certificate's RSA public key could not be opened.", exception);
        }
    }

    private static RSA GetRequiredPrivateKey(X509Certificate2 certificate)
    {
        try
        {
            return certificate.GetRSAPrivateKey()
                ?? throw new SecretProtectionException("The configured certificate has no accessible RSA private key.");
        }
        catch (SecretProtectionException)
        {
            throw;
        }
        catch (Exception exception) when (IsProtectionFailure(exception))
        {
            throw new SecretProtectionException("The certificate's RSA private key could not be opened.", exception);
        }
    }

    private static X509Certificate2? ResolveCurrentUserCertificate(string thumbprint)
    {
        using X509Store store = new(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
        X509Certificate2Collection certificates = store.Certificates;
        X509Certificate2? selected = null;
        bool completed = false;
        try
        {
            foreach (X509Certificate2 certificate in certificates)
            {
                if (string.Equals(certificate.Thumbprint, thumbprint, StringComparison.OrdinalIgnoreCase) &&
                    (selected is null || (!selected.HasPrivateKey && certificate.HasPrivateKey)))
                {
                    selected = certificate;
                }
            }
            completed = true;
            return selected;
        }
        finally
        {
            foreach (X509Certificate2 certificate in certificates)
            {
                if (!completed || !ReferenceEquals(certificate, selected))
                {
                    certificate.Dispose();
                }
            }
        }
    }

    private static string NormalizeThumbprint(string? thumbprint)
    {
        if (string.IsNullOrWhiteSpace(thumbprint))
        {
            throw new SecretProtectionException("A certificate thumbprint configuration is required.");
        }

        StringBuilder normalized = new(thumbprint.Length);
        foreach (char character in thumbprint)
        {
            if (character is ' ' or '\t' or '\r' or '\n' or ':')
            {
                continue;
            }

            if (!Uri.IsHexDigit(character))
            {
                throw new SecretProtectionException("The certificate thumbprint configuration is malformed.");
            }

            normalized.Append(char.ToUpperInvariant(character));
        }

        if (normalized.Length < MinimumThumbprintLength || normalized.Length > MaximumThumbprintLength || (normalized.Length & 1) != 0)
        {
            throw new SecretProtectionException("The certificate thumbprint configuration has an unsupported length.");
        }

        return normalized.ToString();
    }

    private static void WriteMetadata(Span<byte> destination, ReadOnlySpan<byte> wrappedKey, int ciphertextLength)
    {
        int offset = 0;
        Magic.CopyTo(destination[offset..]);
        offset += Magic.Length;
        destination[offset++] = Version;
        destination[offset++] = Suite;
        BinaryPrimitives.WriteUInt16BigEndian(destination.Slice(offset, sizeof(ushort)), checked((ushort)wrappedKey.Length));
        offset += sizeof(ushort);
        wrappedKey.CopyTo(destination[offset..]);
        offset += wrappedKey.Length;
        RandomNumberGenerator.Fill(destination.Slice(offset, NonceSize));
        offset += NonceSize;
        BinaryPrimitives.WriteUInt32BigEndian(destination.Slice(offset, sizeof(uint)), checked((uint)ciphertextLength));
    }

    private static ParsedEnvelope ParseEnvelope(ReadOnlySpan<byte> envelope)
    {
        if (envelope.Length < FixedMetadataSize + 128 + TagSize)
        {
            throw new SecretProtectionException("The secret envelope is truncated.");
        }

        int offset = 0;
        if (!envelope[..Magic.Length].SequenceEqual(Magic))
        {
            throw new SecretProtectionException("The secret envelope has an invalid signature.");
        }

        offset += Magic.Length;
        if (envelope[offset++] != Version || envelope[offset++] != Suite)
        {
            throw new SecretProtectionException("The secret envelope uses an unsupported format or algorithm.");
        }

        int wrappedKeyLength = BinaryPrimitives.ReadUInt16BigEndian(envelope.Slice(offset, sizeof(ushort)));
        offset += sizeof(ushort);
        if (wrappedKeyLength is < 128 or > MaximumWrappedKeyLength)
        {
            throw new SecretProtectionException("The secret envelope has an invalid wrapped key length.");
        }

        long metadataLength = (long)offset + wrappedKeyLength + NonceSize + sizeof(uint);
        if (metadataLength > envelope.Length || envelope.Length - metadataLength < TagSize)
        {
            throw new SecretProtectionException("The secret envelope is truncated.");
        }

        ReadOnlySpan<byte> wrappedKey = envelope.Slice(offset, wrappedKeyLength);
        offset += wrappedKeyLength;
        ReadOnlySpan<byte> nonce = envelope.Slice(offset, NonceSize);
        offset += NonceSize;
        uint ciphertextLength = BinaryPrimitives.ReadUInt32BigEndian(envelope.Slice(offset, sizeof(uint)));
        offset += sizeof(uint);

        if (ciphertextLength > MaximumPlaintextLength || (long)offset + ciphertextLength + TagSize != envelope.Length)
        {
            throw new SecretProtectionException("The secret envelope has an invalid ciphertext length.");
        }

        int cipherLength = checked((int)ciphertextLength);
        return new ParsedEnvelope(
            wrappedKey,
            nonce,
            envelope.Slice(offset, cipherLength),
            envelope.Slice(offset + cipherLength, TagSize),
            envelope[..offset]);
    }

    private static bool IsProtectionFailure(Exception exception) =>
        exception is CryptographicException or ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException or NotSupportedException or OverflowException;

    private readonly ref struct ParsedEnvelope(
        ReadOnlySpan<byte> wrappedKey,
        ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> ciphertext,
        ReadOnlySpan<byte> tag,
        ReadOnlySpan<byte> metadata)
    {
        public ReadOnlySpan<byte> WrappedKey { get; } = wrappedKey;
        public ReadOnlySpan<byte> Nonce { get; } = nonce;
        public ReadOnlySpan<byte> Ciphertext { get; } = ciphertext;
        public ReadOnlySpan<byte> Tag { get; } = tag;
        public ReadOnlySpan<byte> Metadata { get; } = metadata;
    }
}
