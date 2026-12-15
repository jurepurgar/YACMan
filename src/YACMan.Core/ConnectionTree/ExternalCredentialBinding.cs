using YACMan.Abstractions.Credentials;
using YACMan.Core.Secrets;

namespace YACMan.Core.ConnectionTree;

// The configured external source for a credential: which source to use, its stored settings and the optional lookup account secret.
public sealed record ExternalSourceSelection(string SourceId, object Settings, SecretReference? LookupSecret, bool UsesLookupSecret);

// Connects a stored source configuration to an IExternalCredentialSource by building the source-specific lookup data.
public interface IExternalCredentialBinding
{
    string SourceId { get; }
    ValueTask<ExternalCredential> GetCredentialAsync(string target, object settings, ExternalLookupIdentity? identity,
        CancellationToken cancellationToken);
}

public sealed class ExternalCredentialBinding<TLookup>(IExternalCredentialSource source,
    Func<object, ExternalLookupIdentity?, TLookup> createLookup) : IExternalCredentialBinding
{
    public string SourceId => source.Id;

    public ValueTask<ExternalCredential> GetCredentialAsync(string target, object settings, ExternalLookupIdentity? identity,
        CancellationToken cancellationToken) =>
        source.GetCredentialAsync(new ExternalCredentialRequest<TLookup>(target, createLookup(settings, identity)), cancellationToken);
}
