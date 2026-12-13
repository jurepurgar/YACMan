using YACMan.Core.ConnectionTree;

namespace YACMan.App;

internal enum SettingsEditingLevel { Global, File, Group, Connection }

internal sealed record SettingsEditingContext(ConnectionWorkspace Workspace, Guid FileId, SettingsEditingLevel Level, Guid? ParentId)
{
    public ResolvedSetting<ProfileSelection>? InheritedCredentials => Level switch
    {
        SettingsEditingLevel.Global => null,
        SettingsEditingLevel.File => Workspace.GlobalDefaults.Credentials is { } global ? new(global, new(SettingsSourceKind.Global)) : null,
        _ => Workspace.ResolveCredentials(FileId, ParentId)
    };
}
