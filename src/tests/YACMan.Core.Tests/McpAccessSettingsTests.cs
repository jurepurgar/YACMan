using Xunit;
using YACMan.Core.ConnectionSettings.Mcp;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Storage;

namespace YACMan.Core.Tests;

public sealed class McpAccessSettingsTests
{
    [Fact]
    public void FileGroupAndEntryPoliciesRoundTripAndResolveByWholeSection()
    {
        Guid fileId = Guid.NewGuid();
        ConnectionEntry inheritedEntry = new(Guid.NewGuid(), "Inherited", ConnectionType.Rdp, "host");
        ConnectionEntry groupInheritedEntry = new(Guid.NewGuid(), "Group inherited", ConnectionType.Ssh, "host");
        McpAccessSettings entryPolicy = new(true, ["list_directory"]);
        ConnectionEntry overriddenEntry = new(Guid.NewGuid(), "Overridden", ConnectionType.Ssh, "host", new([entryPolicy]));
        McpAccessSettings filePolicy = new(true, ["read_file", "list_directory"]);
        McpAccessSettings groupPolicy = new(false, ["read_file"]);
        ConnectionGroup inheritedGroup = new(Guid.NewGuid(), "Inherited", [inheritedEntry]);
        ConnectionGroup overriddenGroup = new(Guid.NewGuid(), "Overridden", [groupInheritedEntry, overriddenEntry], new([groupPolicy]));
        ConnectionGroup root = new(Guid.NewGuid(), "Root", [], groups: [inheritedGroup, overriddenGroup]);
        ConnectionDocument document = new(fileId, "File", [root], new([filePolicy]));
        string directory = Path.Combine(Path.GetTempPath(), "YACManMcpTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            string path = Path.Combine(directory, "connections.yacman");
            JsonFileStorage storage = new();
            storage.CreateConnection(path, new(document, []));
            ConnectionDocument loaded = storage.LoadConnection(path).Document;
            ConnectionWorkspace workspace = new([loaded]);

            ResolvedSetting<McpAccessSettings> inherited = workspace.ResolveSection<McpAccessSettings>(fileId, inheritedEntry.Id, McpAccessSettings.Default);
            Assert.True(inherited.Value.McpVisible);
            Assert.Equal(filePolicy.AllowedToolIds, inherited.Value.AllowedToolIds);
            Assert.Equal(new SettingsSource(SettingsSourceKind.File, fileId), inherited.Source);

            ResolvedSetting<McpAccessSettings> groupInherited = workspace.ResolveSection<McpAccessSettings>(fileId, groupInheritedEntry.Id, McpAccessSettings.Default);
            Assert.False(groupInherited.Value.McpVisible);
            Assert.Equal(["read_file"], groupInherited.Value.AllowedToolIds);
            Assert.Equal(new SettingsSource(SettingsSourceKind.Node, fileId, overriddenGroup.Id), groupInherited.Source);

            ResolvedSetting<McpAccessSettings> overridden = workspace.ResolveSection<McpAccessSettings>(fileId, overriddenEntry.Id, McpAccessSettings.Default);
            Assert.True(overridden.Value.McpVisible);
            Assert.Equal(["list_directory"], overridden.Value.AllowedToolIds);
            Assert.Equal(new SettingsSource(SettingsSourceKind.Node, fileId, overriddenEntry.Id), overridden.Source);

            ConnectionDocument reset = ConnectionDocumentEditor.EditEntry(loaded, overriddenGroup.Id, overriddenEntry.Id,
                overriddenEntry.Name, overriddenEntry.Host, SettingsOverrides.Empty);
            ResolvedSetting<McpAccessSettings> restored = new ConnectionWorkspace([reset])
                .ResolveSection<McpAccessSettings>(fileId, overriddenEntry.Id, McpAccessSettings.Default);
            Assert.False(restored.Value.McpVisible);
            Assert.Equal(["read_file"], restored.Value.AllowedToolIds);
            Assert.Equal(new SettingsSource(SettingsSourceKind.Node, fileId, overriddenGroup.Id), restored.Source);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void EntryCanOverrideVisibleGroupWithHiddenEmptyAllowlist()
    {
        ConnectionEntry server = new(Guid.NewGuid(), "Server", ConnectionType.Rdp, "host");
        ConnectionGroup group = new(Guid.NewGuid(), "Group", [server], new([new McpAccessSettings(true, ["read_file"])]));
        ConnectionDocument file = new(Guid.NewGuid(), "File", [group]);
        ConnectionDocument updated = ConnectionDocumentEditor.EditEntry(file, group.Id, server.Id,
            server.Name, server.Host, new([new McpAccessSettings(false, [])]));

        ResolvedSetting<McpAccessSettings> resolved = new ConnectionWorkspace([updated])
            .ResolveSection<McpAccessSettings>(file.Id, server.Id, McpAccessSettings.Default);
        Assert.False(resolved.Value.McpVisible);
        Assert.Empty(resolved.Value.AllowedToolIds);
        Assert.Equal(new SettingsSource(SettingsSourceKind.Node, file.Id, server.Id), resolved.Source);
        Assert.Null(file.FindEntry(server.Id).Overrides.GetSection<McpAccessSettings>());
    }

    [Fact]
    public void GlobalSettingsCannotContainMcpAccessPolicyAndToolIdsMustBeValid()
    {
        McpAccessSettings policy = new(true, ["read_file"]);
        Assert.Throws<ArgumentException>(() => new ConnectionWorkspace([], new([policy])));
        Assert.Throws<ArgumentException>(() => new McpAccessSettings(true, ["read_file", "read_file"]));
        Assert.Throws<ArgumentException>(() => new McpAccessSettings(true, [" read_file"]));
    }
}
