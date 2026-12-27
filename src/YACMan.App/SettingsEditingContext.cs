using YACMan.App.Credentials;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;

namespace YACMan.App;

internal enum SettingsEditingLevel { Global, File, Group, Connection }

internal sealed record SettingsEditingContext(ConnectionWorkspace Workspace, Guid FileId, SettingsEditingLevel Level, Guid? ParentId,
    ProfileEditingService? Service = null)
{
    public ConnectionWorkspace CurrentWorkspace => Service?.Workspace ?? Workspace;

    public Func<string, ProviderConfiguration?>? SecretProtectionConfigurationDraft { get; set; }

    public ProviderConfiguration? GetSecretProtectionConfiguration(string providerId)
    {
        if (SecretProtectionConfigurationDraft is { } draft)
        {
            return draft(providerId);
        }

        ConnectionWorkspace workspace = CurrentWorkspace;
        ProviderConfiguration? local = Level == SettingsEditingLevel.Global ? null : workspace.Files
            .FirstOrDefault(file => file.Id == FileId)?.Overrides.GetSection<SecretProtectionSettings>()?.GetConfiguration(providerId);
        return local ?? workspace.GlobalDefaults.GetSection<SecretProtectionSettings>()?.GetConfiguration(providerId);
    }

    public void OpenSource(SettingsSource source)
    {
        Service?.OpenSource(source);
    }

    public static string SourceLinkText(SettingsSource source)
    {
        return source.Kind switch
        {
            SettingsSourceKind.Global => "Edit global settings",
            SettingsSourceKind.File => "Edit connection file",
            SettingsSourceKind.Node => "Edit group",
            _ => "Edit source"
        };
    }

    public ResolvedSetting<ProfileSelection>? InheritedCredentials => Level switch
    {
        SettingsEditingLevel.Global => null,
        SettingsEditingLevel.File => CurrentWorkspace.GlobalDefaults.Credentials is { } global ? new(global, new(SettingsSourceKind.Global)) : null,
        _ => CurrentWorkspace.ResolveCredentials(FileId, ParentId)
    };

    public ResolvedSetting<T>? InheritedSection<T>() where T : SettingsSection => Level switch
    {
        SettingsEditingLevel.Global => null,
        SettingsEditingLevel.File => CurrentWorkspace.GlobalDefaults.GetSection<T>() is { } global ? new(global, new(SettingsSourceKind.Global)) : null,
        _ => CurrentWorkspace.ResolveSection<T>(FileId, ParentId)
    };

    public ResolvedSetting<T> InheritedSection<T>(T protocolDefault) where T : SettingsSection =>
        InheritedSection<T>() ?? new(protocolDefault, new(SettingsSourceKind.ProtocolDefault));
}
