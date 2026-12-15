namespace YACMan.Abstractions.Credentials;

// Retrieves a credential for a target from an external system such as LAPS. Implementations must not persist retrieved passwords.
public interface IExternalCredentialSource
{
    // Stable identifier, e.g. "laps".
    string Id { get; }
    string DisplayName { get; }

    // TLookup is the source-specific data needed to perform the lookup (e.g. LapsLookup, a URL or an API key).
    // Throw ExternalCredentialException for unsupported lookup types and for lookup, decryption and authentication failures.
    ValueTask<ExternalCredential> GetCredentialAsync<TLookup>(ExternalCredentialRequest<TLookup> request,
        CancellationToken cancellationToken = default);
}

public sealed record ExternalCredentialRequest<TLookup>
{
    public ExternalCredentialRequest(string target, TLookup lookup)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        Target = target;
        Lookup = lookup;
    }

    public string Target { get; }
    public TLookup Lookup { get; }
}

// Password is borrowed UTF-8 and only valid during the call; a null identity means use the current Windows account.
public sealed record ExternalLookupIdentity(string Username, string? Domain, ReadOnlyMemory<byte> Password);

public sealed record LapsLookup(string Domain, ExternalLookupIdentity? Identity);

public sealed record ExternalCredentialMetadata
{
    public ExternalCredentialMetadata(string sourceId, string name, string? displayName = null, string? description = null,
        DateTimeOffset? expiresAt = null, DateTimeOffset? retrievedAt = null, IReadOnlyDictionary<string, string>? properties = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        SourceId = sourceId;
        Name = name;
        DisplayName = displayName ?? name;
        Description = description;
        ExpiresAt = expiresAt;
        RetrievedAt = retrievedAt ?? DateTimeOffset.UtcNow;
        Properties = properties ?? new Dictionary<string, string>();
    }

    public string SourceId { get; }
    public string Name { get; }
    public string DisplayName { get; }
    public string? Description { get; }
    public DateTimeOffset? ExpiresAt { get; }
    public DateTimeOffset RetrievedAt { get; }
    public IReadOnlyDictionary<string, string> Properties { get; }
}

public sealed class ExternalCredentialException(string message, Exception? innerException = null) : Exception(message, innerException)
{
}
