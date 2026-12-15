using System.Text;
using YACMan.Abstractions.Credentials;

namespace YACMan.Laps;

public sealed class LapsCredentialSource : IExternalCredentialSource
{
    public const string SourceId = "laps";

    public string Id => SourceId;
    public string DisplayName => "LAPS";

    public ValueTask<ExternalCredential> GetCredentialAsync<TLookup>(ExternalCredentialRequest<TLookup> request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (request.Lookup is not LapsLookup lookup)
        {
            throw new ExternalCredentialException($"LAPS does not support lookup data of type {typeof(TLookup).Name}.");
        }

        // Directory retrieval (Windows LAPS and legacy LAPS) is not implemented yet; this returns placeholder data.
        string host = request.Target.Split('.')[0];
        Dictionary<string, string> properties = new()
        {
            ["target"] = request.Target,
            ["domain"] = lookup.Domain,
            ["lookupIdentity"] = lookup.Identity?.Username ?? "current account",
        };

        DateTimeOffset now = DateTimeOffset.UtcNow;
        ExternalCredentialMetadata metadata = new(Id, $"{host}\\Administrator", $"{host} local administrator",
            "Local administrator password managed by LAPS.", now.AddDays(30), now, properties);
        return ValueTask.FromResult(new ExternalCredential("Administrator", host,
            Encoding.UTF8.GetBytes($"LapsPlaceholder-{host}"), metadata));
    }
}
