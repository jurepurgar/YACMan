using YACMan.Abstractions.Credentials;
using YACMan.Core.ConnectionTree;
using YACMan.Laps;

namespace YACMan.App.Credentials;

// Single registration point for external credential providers, shared by connections and the credential editor.
internal static class ExternalCredentialSources
{
    public const string Laps = LapsCredentialSource.SourceId;

    public static IReadOnlyList<IExternalCredentialBinding> Bindings { get; } =
    [
        new ExternalCredentialBinding<LapsLookup>(new LapsCredentialSource(),
            (settings, identity) => new(((LapsSettings)settings).Domain, identity)),
    ];

    public static bool IsAvailable(string sourceId) => Bindings.Any(binding => binding.SourceId == sourceId);
}
