using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using YACMan.Abstractions.Secrets;

namespace YACMan.Core.Secrets;

public sealed record SecretProtectorDescriptor(string Id, string DisplayName, bool RequiresConfiguration);

public sealed partial class SecretStore : IDisposable
{
    private const int SessionDataBlockSize = 16;
    private const int SessionLengthPrefixSize = sizeof(int);
    private const uint CryptProtectMemorySameProcess = 0;

    private readonly Lock sync = new();
    private readonly SemaphoreSlim resolveGate = new(1, 1);
    private readonly Dictionary<SecretReference, ProtectedSecret> secrets = [];
    private readonly Dictionary<SecretReference, byte[]> sessionCiphertexts = [];
    private readonly Dictionary<string, ISecretProtector> providers = [with(StringComparer.Ordinal)];
    private bool disposed;

    public SecretStore(IEnumerable<ISecretProtector> providers)
    {
        ArgumentNullException.ThrowIfNull(providers);
        foreach (ISecretProtector provider in providers)
        {
            ArgumentNullException.ThrowIfNull(provider);
            ArgumentException.ThrowIfNullOrWhiteSpace(provider.Id);
            if (!this.providers.TryAdd(provider.Id, provider))
            {
                throw new ArgumentException($"Duplicate protection provider: {provider.Id}.", nameof(providers));
            }
        }
    }

    public IReadOnlyList<string> ProtectorIds
    {
        get
        {
            lock (sync)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                return Array.AsReadOnly(providers.Keys.ToArray());
            }
        }
    }

    public IReadOnlyList<SecretProtectorDescriptor> Providers
    {
        get
        {
            lock (sync)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                return Array.AsReadOnly(providers.Values.Select(provider => new SecretProtectorDescriptor(provider.Id, provider.DisplayName,
                    provider.RequiresConfiguration)).ToArray());
            }
        }
    }

    public ProtectedSecret Protect(SecretReference reference, SecretKind kind, string name, string providerId,
        SecretValue value, string? username = null, string? domain = null,
        string? privateKeyPath = null, bool hasPassphrase = false, ProviderConfiguration? configuration = null)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        ArgumentNullException.ThrowIfNull(value);
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (!providers.TryGetValue(providerId, out ISecretProtector? protector))
            {
                throw new KeyNotFoundException($"Protection provider '{providerId}' is unavailable.");
            }
            object typedConfiguration = ReadConfiguration(protector, configuration);
            byte[] ciphertext = protector.Protect(value.Bytes.Span, typedConfiguration);
            try
            {
                return new ProtectedSecret(reference, kind, name, providerId, ciphertext, username, domain, privateKeyPath, hasPassphrase);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(ciphertext);
            }
        }
    }

    private static object ReadConfiguration(ISecretProtector protector, ProviderConfiguration? configuration)
    {
        if (configuration is null)
        {
            if (protector.RequiresConfiguration)
            {
                throw new SecretProtectionException($"Configure {protector.DisplayName} before saving a secret.");
            }
            return EmptySecretProtectionConfiguration.Instance;
        }
        if (!protector.RequiresConfiguration)
        {
            throw new SecretProtectionException($"{protector.DisplayName} does not accept a configuration.");
        }
        object result = configuration.Read(protector.ConfigurationType);
        if (!protector.ConfigurationType.IsInstanceOfType(result))
        {
            throw new SecretProtectionException($"Invalid configuration for {protector.DisplayName}.");
        }
        return result;
    }

    internal IReadOnlyList<(ProtectedSecret Original, ProtectedSecret Replacement)> PrepareReprotection(
        IEnumerable<ProtectedSecret> records, IReadOnlyDictionary<string, ProviderConfiguration?> configurations,
        IReadOnlyDictionary<string, ProviderConfiguration> previousConfigurations)
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            List<(ProtectedSecret, ProtectedSecret)> replacements = [];
            foreach (ProtectedSecret record in records)
            {
                if (record.ProviderId is not { } id || !configurations.TryGetValue(id, out ProviderConfiguration? target))
                {
                    continue;
                }
                if (!providers.TryGetValue(id, out ISecretProtector? protector) || !protector.RequiresConfiguration)
                {
                    throw new SecretProtectionException($"Cannot re-protect '{record.Name}': provider '{id}' is unavailable or cannot be configured.");
                }
                if (target is null)
                {
                    throw new SecretProtectionException($"Cannot remove the configuration for '{protector.DisplayName}' while '{record.Name}' uses it.");
                }
                byte[] ciphertext = record.GetCiphertext()!;
                try
                {
                    object configuration = ReadConfiguration(protector, target);
                    byte[] plaintext;
                    if (!previousConfigurations.TryGetValue(id, out ProviderConfiguration? oldConfiguration))
                    {
                        plaintext = protector.Unprotect(ciphertext, configuration);
                    }
                    else
                    {
                        object previous = ReadConfiguration(protector, oldConfiguration);
                        try
                        {
                            plaintext = protector.Unprotect(ciphertext, previous);
                        }
                        catch (SecretProtectionException previousError)
                        {
                            try
                            {
                                plaintext = protector.Unprotect(ciphertext, configuration);
                            }
                            catch (SecretProtectionException targetError)
                            {
                                throw new SecretProtectionException("Neither the previous nor the selected configuration could decrypt the secret.",
                                    new AggregateException(previousError, targetError));
                            }
                        }
                    }
                    try
                    {
                        byte[] encrypted = protector.Protect(plaintext, configuration);
                        try
                        {
                            replacements.Add((record, new ProtectedSecret(record.Reference, record.Kind, record.Name, id,
                                encrypted, record.Username, record.Domain, record.PrivateKeyPath, record.HasPassphrase)));
                        }
                        finally
                        {
                            CryptographicOperations.ZeroMemory(encrypted);
                        }
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(plaintext);
                    }
                }
                catch (SecretProtectionException exception)
                {
                    throw new SecretProtectionException($"Could not re-protect '{record.Name}': {exception.Message}", exception);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(ciphertext);
                }
            }
            return replacements;
        }
    }

    internal void ReplaceRange(IReadOnlyList<(ProtectedSecret Original, ProtectedSecret Replacement)> replacements)
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            foreach ((ProtectedSecret original, ProtectedSecret replacement) in replacements)
            {
                if (original.Reference != replacement.Reference || !secrets.TryGetValue(original.Reference, out ProtectedSecret? current) || !ReferenceEquals(current, original))
                {
                    throw new InvalidOperationException("A secret changed while it was being re-protected.");
                }
            }
            foreach ((ProtectedSecret original, ProtectedSecret replacement) in replacements)
            {
                secrets[original.Reference] = replacement;
            }
        }
    }

    public void Add(ProtectedSecret secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        AddRange([secret]);
    }

    internal void AddRange(IReadOnlyCollection<ProtectedSecret> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            HashSet<SecretReference> references = [];
            foreach (ProtectedSecret record in records)
            {
                ArgumentNullException.ThrowIfNull(record);
                if (!references.Add(record.Reference) || secrets.ContainsKey(record.Reference))
                {
                    throw new ArgumentException("The secret reference is already registered.", nameof(records));
                }
            }
            foreach (ProtectedSecret record in records)
            {
                secrets.Add(record.Reference, record);
            }
        }
    }

    public void Remove(SecretReference reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (!secrets.Remove(reference))
            {
                throw new KeyNotFoundException("The secret is not registered.");
            }

            if (sessionCiphertexts.Remove(reference, out byte[]? ciphertext))
            {
                CryptographicOperations.ZeroMemory(ciphertext);
            }
        }
    }

    public IReadOnlyList<ProtectedSecret> Snapshot()
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            return Array.AsReadOnly(secrets.Values.ToArray());
        }
    }

    // The prompt transfers ownership of its result; callers own the returned value. A null result means cancellation.
    // The callback may run off the UI thread and must not re-enter this store's ResolveAsync method.
    public async ValueTask<SecretValue?> ResolveAsync(SecretReference reference,
        Func<SecretPrompt, CancellationToken, ValueTask<SecretValue?>> prompt, CancellationToken cancellationToken = default,
        ProviderConfiguration? configuration = null)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(prompt);
        await resolveGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ProtectedSecret secret;
            byte[]? session;
            lock (sync)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                if (!secrets.TryGetValue(reference, out secret!))
                {
                    throw new KeyNotFoundException("The secret is not registered.");
                }

                session = sessionCiphertexts.TryGetValue(reference, out byte[]? cached) ? [.. cached] : null;
            }

            if (session is not null)
            {
                try
                {
                    return SecretValue.TakeOwnership(UnprotectSessionValue(session));
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(session);
                }
            }

            SecretPrompt request;
            if (secret.IsMemoryOnly)
            {
                request = new(secret, SecretPromptReason.NotSaved);
            }
            else if (!providers.TryGetValue(secret.ProviderId!, out ISecretProtector? protector))
            {
                request = new(secret, SecretPromptReason.ProviderUnavailable, $"Protection provider '{secret.ProviderId}' is unavailable.");
            }
            else
            {
                try
                {
                    return SecretValue.TakeOwnership(protector.Unprotect(secret.GetCiphertext()!, ReadConfiguration(protector, configuration)));
                }
                catch (SecretProtectionException exception)
                {
                    request = new(secret, SecretPromptReason.DecryptionFailed, exception.Message);
                }
            }

            SecretValue? value = await prompt(request, cancellationToken).ConfigureAwait(false);
            if (value is null)
            {
                return null;
            }

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                byte[] encrypted = ProtectSessionValue(value.Bytes.Span);
                lock (sync)
                {
                    if (disposed || !secrets.TryGetValue(reference, out ProtectedSecret? current) || !ReferenceEquals(current, secret))
                    {
                        CryptographicOperations.ZeroMemory(encrypted);
                        ObjectDisposedException.ThrowIf(disposed, this);
                        throw new InvalidOperationException("The secret changed while it was being requested.");
                    }
                    sessionCiphertexts.Add(reference, encrypted);
                }
                return value;
            }
            catch
            {
                value.Dispose();
                throw;
            }
        }
        finally
        {
            resolveGate.Release();
        }
    }

    private static byte[] ProtectSessionValue(ReadOnlySpan<byte> plaintext)
    {
        int bufferLength;
        try
        {
            int requiredLength = checked(plaintext.Length + SessionLengthPrefixSize);
            bufferLength = Math.Max(SessionDataBlockSize,
                checked((requiredLength + SessionDataBlockSize - 1) / SessionDataBlockSize * SessionDataBlockSize));
        }
        catch (OverflowException exception)
        {
            throw new SecretProtectionException("The session secret is too large to protect in memory.", exception);
        }

        byte[] buffer = new byte[bufferLength];
        BinaryPrimitives.WriteInt32LittleEndian(buffer, plaintext.Length);
        plaintext.CopyTo(buffer.AsSpan(SessionLengthPrefixSize));
        bool succeeded = false;
        try
        {
            if (!OperatingSystem.IsWindows())
            {
                throw new PlatformNotSupportedException("Session secret protection requires Windows DPAPI.");
            }
            if (!CryptProtectMemory(buffer, checked((uint)buffer.Length), CryptProtectMemorySameProcess))
            {
                throw new CryptographicException("CryptProtectMemory failed.", new Win32Exception(Marshal.GetLastPInvokeError()));
            }

            succeeded = true;
            return buffer;
        }
        catch (Exception exception) when (exception is CryptographicException or PlatformNotSupportedException)
        {
            throw new SecretProtectionException("DPAPI could not protect the session secret in memory.", exception);
        }
        finally
        {
            if (!succeeded)
            {
                CryptographicOperations.ZeroMemory(buffer);
            }
        }
    }

    private static byte[] UnprotectSessionValue(ReadOnlySpan<byte> ciphertext)
    {
        if (ciphertext.Length < SessionDataBlockSize || ciphertext.Length % SessionDataBlockSize != 0)
        {
            throw new SecretProtectionException("The in-memory session secret has an invalid protected length.");
        }
        if (!OperatingSystem.IsWindows())
        {
            throw new SecretProtectionException("Session secret protection requires Windows DPAPI.");
        }

        byte[] buffer = ciphertext.ToArray();
        try
        {
            if (!CryptUnprotectMemory(buffer, checked((uint)buffer.Length), CryptProtectMemorySameProcess))
            {
                throw new CryptographicException("CryptUnprotectMemory failed.", new Win32Exception(Marshal.GetLastPInvokeError()));
            }

            int plaintextLength = BinaryPrimitives.ReadInt32LittleEndian(buffer);
            if (plaintextLength < 0 || plaintextLength > buffer.Length - SessionLengthPrefixSize)
            {
                throw new SecretProtectionException("The in-memory session secret has an invalid length prefix.");
            }

            return buffer.AsSpan(SessionLengthPrefixSize, plaintextLength).ToArray();
        }
        catch (SecretProtectionException)
        {
            throw;
        }
        catch (CryptographicException exception)
        {
            throw new SecretProtectionException("DPAPI could not unprotect the session secret in this process.", exception);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(buffer);
        }
    }

    [LibraryImport("crypt32.dll", EntryPoint = "CryptProtectMemory", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptProtectMemory([In, Out] byte[] data, uint dataLength, uint flags);

    [LibraryImport("crypt32.dll", EntryPoint = "CryptUnprotectMemory", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptUnprotectMemory([In, Out] byte[] data, uint dataLength, uint flags);

    public void Dispose()
    {
        lock (sync)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            foreach (byte[] ciphertext in sessionCiphertexts.Values)
            {
                CryptographicOperations.ZeroMemory(ciphertext);
            }

            sessionCiphertexts.Clear();
            secrets.Clear();
        }
    }
}
