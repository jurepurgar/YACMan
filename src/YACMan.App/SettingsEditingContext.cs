using YACMan.Core.ConnectionTree;

namespace YACMan.App;

internal enum SettingsEditingLevel { Global, File, Group, Connection }

internal sealed record SettingsEditingContext(ConnectionWorkspace Workspace, Guid FileId, SettingsEditingLevel Level, Guid? ParentId,
    Action<SettingsSource>? NavigateSource = null)
{
    public void OpenSource(SettingsSource source)
    {
        NavigateSource?.Invoke(source);
    }

    public string SourceLinkText(SettingsSource source)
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
        SettingsEditingLevel.File => Workspace.GlobalDefaults.Credentials is { } global ? new(global, new(SettingsSourceKind.Global)) : null,
        _ => Workspace.ResolveCredentials(FileId, ParentId)
    };

    public ResolvedSetting<T>? InheritedSection<T>() where T : SettingsSection => Level switch
    {
        SettingsEditingLevel.Global => null,
        SettingsEditingLevel.File => Workspace.GlobalDefaults.GetSection<T>() is { } global ? new(global, new(SettingsSourceKind.Global)) : null,
        _ => Workspace.ResolveSection<T>(FileId, ParentId)
    };

    public ResolvedSetting<T> InheritedSection<T>(T protocolDefault) where T : SettingsSection =>
        InheritedSection<T>() ?? new(protocolDefault, new(SettingsSourceKind.ProtocolDefault));
}
