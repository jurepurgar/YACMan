using System.Security.Cryptography;

namespace YACMan.Abstractions.Credentials;

// Owns the password buffer and zeroes it on disposal.
public sealed class ExternalCredential : IDisposable
{
    private byte[]? password;

    // Takes ownership of the UTF-8 password buffer.
    public ExternalCredential(string username, string? domain, byte[] password, ExternalCredentialMetadata metadata)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(username);
        ArgumentNullException.ThrowIfNull(password);
        ArgumentNullException.ThrowIfNull(metadata);
        Username = username;
        Domain = domain;
        Metadata = metadata;
        this.password = password;
    }

    public string Username { get; }
    public string? Domain { get; }
    public ExternalCredentialMetadata Metadata { get; }
    public ReadOnlyMemory<byte> Password => password ?? throw new ObjectDisposedException(nameof(ExternalCredential));

    public void Dispose()
    {
        if (password is { } value)
        {
            CryptographicOperations.ZeroMemory(value);
            password = null;
        }
    }
}
