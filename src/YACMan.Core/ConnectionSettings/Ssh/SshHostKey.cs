using System.Security.Cryptography;

namespace YACMan.Core.ConnectionSettings.Ssh;

public sealed class SshHostKey
{
    private readonly byte[] key;

    public SshHostKey(string host, int port, string algorithm, byte[] key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentException.ThrowIfNullOrWhiteSpace(algorithm);
        ArgumentNullException.ThrowIfNull(key);
        if (port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port), "The port must be between 1 and 65535.");
        }
        if (key.Length == 0)
        {
            throw new ArgumentException("The host key cannot be empty.", nameof(key));
        }
        Host = host;
        Port = port;
        Algorithm = algorithm;
        this.key = (byte[])key.Clone();
    }

    public string Host { get; }
    public int Port { get; }
    public string Algorithm { get; }
    public string Fingerprint => "SHA256:" + Convert.ToBase64String(SHA256.HashData(key)).TrimEnd('=');
    public byte[] GetKey() => (byte[])key.Clone();

    internal bool IsSameEndpoint(SshHostKey other) => Port == other.Port &&
        string.Equals(Host, other.Host, StringComparison.OrdinalIgnoreCase);

    internal bool HasSameKey(SshHostKey other) => key.AsSpan().SequenceEqual(other.key);
}

public enum SshHostKeyStatus { Unknown, Match, Changed }
public enum SshHostKeyScope { ConnectionFile, Application }

public sealed record SshHostKeyDecision(SshHostKeyStatus Status, SshHostKeyScope? Scope, SshHostKey? TrustedKey);

public static class SshHostKeyPolicy
{
    public static SshHostKeyDecision Evaluate(SshHostKey presented, IEnumerable<SshHostKey> fileKeys,
        IEnumerable<SshHostKey> applicationKeys)
    {
        ArgumentNullException.ThrowIfNull(presented);
        ArgumentNullException.ThrowIfNull(fileKeys);
        ArgumentNullException.ThrowIfNull(applicationKeys);
        SshHostKey? fileKey = Find(presented, fileKeys);
        SshHostKey? applicationKey = Find(presented, applicationKeys);
        SshHostKey? trusted = fileKey ?? applicationKey;
        if (trusted is null)
        {
            return new(SshHostKeyStatus.Unknown, null, null);
        }

        SshHostKeyScope scope = fileKey is null ? SshHostKeyScope.Application : SshHostKeyScope.ConnectionFile;
        return new(trusted.HasSameKey(presented) ? SshHostKeyStatus.Match : SshHostKeyStatus.Changed, scope, trusted);
    }

    private static SshHostKey? Find(SshHostKey presented, IEnumerable<SshHostKey> keys)
    {
        SshHostKey? match = null;
        foreach (SshHostKey key in keys)
        {
            if (key is null)
            {
                throw new ArgumentException("A host key cannot be null.", nameof(keys));
            }
            if (key.IsSameEndpoint(presented))
            {
                if (match is not null)
                {
                    throw new ArgumentException("Multiple host keys are configured for the same endpoint.", nameof(keys));
                }
                match = key;
            }
        }
        return match;
    }
}
