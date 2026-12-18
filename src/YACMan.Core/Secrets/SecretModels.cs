using System.Security.Cryptography;

namespace YACMan.Core.Secrets;

public enum SecretKind { UsernamePassword, GatewayToken, GatewayCookie, SshKeyFile }

public sealed record SecretReference
{
    public SecretReference(Guid id, Guid? fileId = null)
    {
        if (id == Guid.Empty || fileId == Guid.Empty)
        {
            throw new ArgumentException("Secret and file IDs cannot be empty.");
        }
        Id = id;
        FileId = fileId;
    }

    public Guid Id { get; }
    public Guid? FileId { get; }
}

public sealed class ProtectedSecret
{
    private readonly byte[]? ciphertext;

    public ProtectedSecret(SecretReference reference, SecretKind kind, string name, string? providerId = null,
        byte[]? ciphertext = null, string? username = null, string? domain = null,
        string? privateKeyPath = null, bool hasPassphrase = false)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind));
        }

        if ((providerId is null) != (ciphertext is null))
        {
            throw new ArgumentException("A provider and ciphertext must either both be present or both be absent.");
        }
        if (providerId is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
            if (ciphertext!.Length == 0)
            {
                throw new ArgumentException("Ciphertext cannot be empty.", nameof(ciphertext));
            }
        }
        if (kind == SecretKind.SshKeyFile)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(privateKeyPath);
            if (!hasPassphrase && ciphertext is not null)
            {
                throw new ArgumentException("An unencrypted private key cannot have a saved passphrase.");
            }
        }
        else if (privateKeyPath is not null || hasPassphrase)
        {
            throw new ArgumentException("Private key metadata is only valid for SSH private key credentials.");
        }

        Reference = reference;
        Kind = kind;
        Name = name;
        ProviderId = providerId;
        this.ciphertext = ciphertext?.ToArray();
        Username = username;
        Domain = domain;
        PrivateKeyPath = privateKeyPath;
        HasPassphrase = hasPassphrase;
    }

    public SecretReference Reference { get; }
    public SecretKind Kind { get; }
    public string Name { get; }
    public string? ProviderId { get; }
    public string? Username { get; }
    public string? Domain { get; }
    public string? PrivateKeyPath { get; }
    public bool HasPassphrase { get; }
    public bool IsMemoryOnly => ciphertext is null;
    public byte[]? GetCiphertext() => ciphertext?.ToArray();
}

// Dispose promptly; Bytes is a borrowed view that becomes zeroed on disposal.
public sealed class SecretValue : IDisposable
{
    private byte[]? bytes;

    public SecretValue(ReadOnlySpan<byte> value)
    {
        bytes = value.ToArray();
    }

    internal static SecretValue TakeOwnership(byte[] value) => new(value);

    private SecretValue(byte[] value)
    {
        bytes = value;
    }

    public ReadOnlyMemory<byte> Bytes => bytes ?? throw new ObjectDisposedException(nameof(SecretValue));

    public void Dispose()
    {
        if (bytes is { } value)
        {
            CryptographicOperations.ZeroMemory(value);
            bytes = null;
        }
    }
}

public enum SecretPromptReason { NotSaved, DecryptionFailed, ProviderUnavailable }
public sealed record SecretPrompt(ProtectedSecret Secret, SecretPromptReason Reason, string? Detail = null);
