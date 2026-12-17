using System.Text.Json;
using System.Text.Json.Nodes;
using YACMan.Core.ConnectionSettings.PowerShell;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Storage;
using Xunit;

namespace YACMan.Core.Tests;

public sealed class PowerShellRemotingSettingsTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "YACManTests-" + Guid.NewGuid().ToString("N"));
    private readonly JsonFileStorage storage = new();

    public PowerShellRemotingSettingsTests() => Directory.CreateDirectory(directory);
    public void Dispose() => Directory.Delete(directory, recursive: true);

    [Fact]
    public void SettingsValidatePortsAndConfigurationName()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PowerShellRemotingSettings(false, 0, "Microsoft.PowerShell"));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PowerShellRemotingSettings(true, 65536, "Microsoft.PowerShell"));
        Assert.Throws<ArgumentException>(() => new PowerShellRemotingSettings(false, 5985, "  "));
        Assert.Equal("Custom", new PowerShellRemotingSettings(true, 5986, " Custom ").ConfigurationName);
        Assert.Equal(new PowerShellRemotingSettings(false, 5985, "Microsoft.PowerShell"), PowerShellRemotingSettings.Default);
    }

    [Fact]
    public void PlanResolvesHostAndNearestSettingsForAllRemotingUses()
    {
        Guid fileId = Guid.NewGuid(), entryId = Guid.NewGuid();
        PowerShellRemotingSettings global = new(false, 6000, "Global"), file = new(true, 6001, "File"),
            group = new(true, 6002, "Group"), entry = new(true, 6003, "Entry");
        static SettingsOverrides Overrides(PowerShellRemotingSettings? value) => value is null ? SettingsOverrides.Empty : new([value]);
        ConnectionWorkspace Workspace(PowerShellRemotingSettings? globalValue = null, PowerShellRemotingSettings? fileValue = null,
            PowerShellRemotingSettings? groupValue = null, PowerShellRemotingSettings? entryValue = null, ConnectionType type = ConnectionType.Rdp) => new([
                new ConnectionDocument(fileId, "File", [new ConnectionGroup(Guid.NewGuid(), "Group",
                    [new ConnectionEntry(entryId, "Server", type, "server", Overrides(entryValue))], Overrides(groupValue))], Overrides(fileValue))], Overrides(globalValue));

        PowerShellRemotingPlan plan = PowerShellRemotingPlan.Create(Workspace(), fileId, entryId);
        Assert.Equal("server", plan.Host);
        Assert.Equal(PowerShellRemotingSettings.Default, plan.Settings);
        Assert.Same(global, PowerShellRemotingPlan.Create(Workspace(global), fileId, entryId).Settings);
        Assert.Same(file, PowerShellRemotingPlan.Create(Workspace(global, file), fileId, entryId).Settings);
        Assert.Same(group, PowerShellRemotingPlan.Create(Workspace(global, file, group), fileId, entryId).Settings);
        Assert.Same(entry, PowerShellRemotingPlan.Create(Workspace(global, file, group, entry), fileId, entryId).Settings);
        Assert.Throws<NotSupportedException>(() => PowerShellRemotingPlan.Create(Workspace(type: ConnectionType.Ssh), fileId, entryId));
        Assert.Throws<KeyNotFoundException>(() => PowerShellRemotingPlan.Create(Workspace(), Guid.NewGuid(), entryId));
        Assert.Throws<KeyNotFoundException>(() => PowerShellRemotingPlan.Create(Workspace(), fileId, Guid.NewGuid()));
    }

    [Fact]
    public void EntrySettingsRoundTripAndInvalidFilesAreNotOverwritten()
    {
        string path = Path.Combine(directory, "connections.json");
        PowerShellRemotingSettings settings = new(true, 5986, "Custom.Endpoint");
        ConnectionEntry entry = new(Guid.NewGuid(), "Server", ConnectionType.Rdp, "server", new([settings]));
        ConnectionGroup group = new(Guid.NewGuid(), "Group", [entry]);
        ConnectionDocument document = new(Guid.NewGuid(), "File", [group]);
        storage.SaveConnection(path, new(document, []));
        Assert.Equal(settings, storage.LoadConnection(path).Document.FindEntry(entry.Id).Overrides.GetSection<PowerShellRemotingSettings>());

        JsonNode node = JsonNode.Parse(File.ReadAllText(path))!;
        node["groups"]![0]!["entries"]![0]!["overrides"]!["sections"]![0]!["value"]!["port"] = 0;
        string invalid = node.ToJsonString();
        File.WriteAllText(path, invalid);
        Assert.Throws<ArgumentOutOfRangeException>(() => storage.LoadConnection(path));
        Assert.Throws<ArgumentOutOfRangeException>(() => storage.SaveConnection(path, new(document, [])));
        Assert.Equal(invalid, File.ReadAllText(path));
    }

    [Fact]
    public void UnknownSettingsKindIsRejected()
    {
        string path = Path.Combine(directory, "connections.json");
        ConnectionEntry entry = new(Guid.NewGuid(), "Server", ConnectionType.Rdp, "server", new([PowerShellRemotingSettings.Default]));
        ConnectionDocument document = new(Guid.NewGuid(), "File", [new ConnectionGroup(Guid.NewGuid(), "Group", [entry])]);
        storage.SaveConnection(path, new(document, []));
        JsonNode node = JsonNode.Parse(File.ReadAllText(path))!;
        node["groups"]![0]!["entries"]![0]!["overrides"]!["sections"]![0]!["kind"] = "powershell-unknown";
        File.WriteAllText(path, node.ToJsonString());
        Assert.Throws<JsonException>(() => storage.LoadConnection(path));
    }
}
