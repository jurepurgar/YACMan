using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using YACMan.Core.ConnectionSettings.Mcp;
using YACMan.Core.ConnectionSettings.Rdp;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;
using YACMan.Core.Storage;
using YACMan.Secrets.Dpapi;

namespace YACMan.Core.Tests;

public sealed class JsonFileStorageTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "YACManTests-" + Guid.NewGuid().ToString("N"));
    private readonly JsonFileStorage storage = new();

    public JsonFileStorageTests() => Directory.CreateDirectory(directory);
    private string PathFor(string name) => Path.Combine(directory, name);
    public void Dispose() => Directory.Delete(directory, recursive: true);

    private static ConnectionGroup Branch(ConnectionGroup child) => new(Guid.NewGuid(), "Branch", [], groups: [child]);

    [Fact]
    public void ServerSortOrderRoundTripsDefaultsForOlderFilesAndRejectsInvalidValues()
    {
        string path = PathFor("application.json");
        const int connectedColor = unchecked((int)0xFF2468AC);
        const int disconnectedColor = unchecked((int)0xFF8B5E3C);
        ApplicationData state = new(new(SettingsOverrides.Empty, [], [], serverSortOrder: ServerSortOrder.Status,
            connectedIconColorArgb: connectedColor, disconnectedIconColorArgb: disconnectedColor, useModernVisualStyles: true,
            showSessionTabs: true, mcpEnabled: true, mcpPort: 5099), new([]));
        storage.SaveApplication(path, state);
        GlobalData loaded = storage.LoadApplication(path).Settings;
        Assert.Equal(ServerSortOrder.Status, loaded.ServerSortOrder);
        Assert.Equal(connectedColor, loaded.ConnectedIconColorArgb);
        Assert.Equal(disconnectedColor, loaded.DisconnectedIconColorArgb);
        Assert.True(loaded.UseModernVisualStyles);
        Assert.True(loaded.ShowSessionTabs);
        Assert.True(loaded.McpEnabled);
        Assert.Equal(5099, loaded.McpPort);

        JsonNode node = JsonNode.Parse(File.ReadAllText(path))!;
        node["settings"]!.AsObject().Remove("serverSortOrder");
        node["settings"]!.AsObject().Remove("connectedIconColorArgb");
        node["settings"]!.AsObject().Remove("disconnectedIconColorArgb");
        node["settings"]!.AsObject().Remove("useModernVisualStyles");
        node["settings"]!.AsObject().Remove("showSessionTabs");
        node["settings"]!.AsObject().Remove("mcpEnabled");
        node["settings"]!.AsObject().Remove("mcpPort");
        File.WriteAllText(path, node.ToJsonString());
        GlobalData defaults = storage.LoadApplication(path).Settings;
        Assert.Equal(ServerSortOrder.Name, defaults.ServerSortOrder);
        Assert.Null(defaults.ConnectedIconColorArgb);
        Assert.Null(defaults.DisconnectedIconColorArgb);
        Assert.False(defaults.UseModernVisualStyles);
        Assert.False(defaults.ShowSessionTabs);
        Assert.False(defaults.McpEnabled);
        Assert.Equal(0, defaults.McpPort);

        node["settings"]!["serverSortOrder"] = "Invalid";
        string invalid = node.ToJsonString();
        File.WriteAllText(path, invalid);
        Assert.Throws<JsonException>(() => storage.LoadApplication(path));
        Assert.Throws<JsonException>(() => storage.SaveApplication(path, state));
        Assert.Equal(invalid, File.ReadAllText(path));
        Assert.Throws<ArgumentOutOfRangeException>(() => new GlobalData(SettingsOverrides.Empty, [], [], serverSortOrder: (ServerSortOrder)42));
        Assert.Throws<ArgumentOutOfRangeException>(() => new GlobalData(SettingsOverrides.Empty, [], [], mcpPort: 65536));
    }

    [Theory]
    [InlineData(McpApprovalMode.ApproveEveryCall)]
    [InlineData(McpApprovalMode.ApproveChanges)]
    [InlineData(McpApprovalMode.ApproveCommandsAndScripts)]
    [InlineData(McpApprovalMode.NoApproval)]
    public void McpApprovalModeRoundTripsAndDefaultsForOlderFiles(McpApprovalMode mode)
    {
        string path = PathFor("approval.json");
        storage.SaveApplication(path, new(new(SettingsOverrides.Empty, [], [], mcpApprovalMode: mode), new([])));
        Assert.Equal(mode, storage.LoadApplication(path).Settings.McpApprovalMode);
        JsonNode node = JsonNode.Parse(File.ReadAllText(path))!;
        node["settings"]!.AsObject().Remove("mcpApprovalMode");
        File.WriteAllText(path, node.ToJsonString());
        Assert.Equal(McpApprovalMode.ApproveEveryCall, storage.LoadApplication(path).Settings.McpApprovalMode);
        node["settings"]!["mcpApprovalMode"] = "Invalid";
        File.WriteAllText(path, node.ToJsonString());
        Assert.Throws<JsonException>(() => storage.LoadApplication(path));
        Assert.Throws<ArgumentOutOfRangeException>(() => new GlobalData(SettingsOverrides.Empty, [], [], mcpApprovalMode: (McpApprovalMode)42));
    }

    [Fact]
    public void McpAllowedToolsRoundTripAndLegacySettingsDefaultToReadOnly()
    {
        string path = PathFor("mcp-tools.json");
        string[] allowed = [McpToolIds.ReadFile, McpToolIds.RunCommand];
        storage.SaveApplication(path, new(new(SettingsOverrides.Empty, [], [], mcpAllowedTools: allowed), new([])));
        Assert.Equal([McpToolIds.ReadConnectionTree, .. allowed], storage.LoadApplication(path).Settings.McpAllowedTools);

        JsonNode node = JsonNode.Parse(File.ReadAllText(path))!;
        node["settings"]!.AsObject().Remove("mcpAllowedTools");
        File.WriteAllText(path, node.ToJsonString());
        Assert.Equal(McpToolIds.ReadOnly, storage.LoadApplication(path).Settings.McpAllowedTools);
        Assert.DoesNotContain(McpToolIds.CopyFileFromServer, storage.LoadApplication(path).Settings.McpAllowedTools);

        node["settings"]!["mcpAllowedTools"] = JsonSerializer.SerializeToNode(allowed);
        File.WriteAllText(path, node.ToJsonString());
        Assert.Equal([McpToolIds.ReadConnectionTree, .. allowed], storage.LoadApplication(path).Settings.McpAllowedTools);
        node["settings"]!["mcpAllowedTools"] = new JsonArray();
        File.WriteAllText(path, node.ToJsonString());
        ApplicationData empty = storage.LoadApplication(path);
        Assert.Equal([McpToolIds.ReadConnectionTree], empty.Settings.McpAllowedTools);
        storage.SaveApplication(path, empty);
        Assert.Equal([McpToolIds.ReadConnectionTree], storage.LoadApplication(path).Settings.McpAllowedTools);
        Assert.Throws<ArgumentException>(() => new GlobalData(SettingsOverrides.Empty, [], [], mcpAllowedTools: ["duplicate", "duplicate"]));
    }

    [Fact]
    public void McpSettingsDefaultToDisabledAndRequirePortWhenEnabled()
    {
        string path = PathFor("mcp-settings.json");
        ApplicationData state = new(new(SettingsOverrides.Empty, [], []), new([]));
        storage.SaveApplication(path, state);
        JsonNode node = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.False(node["settings"]!.AsObject().ContainsKey("mcpEnabled"));
        Assert.False(node["settings"]!.AsObject().ContainsKey("mcpPort"));
        Assert.False(storage.LoadApplication(path).Settings.McpEnabled);
        Assert.Equal(0, storage.LoadApplication(path).Settings.McpPort);
        Assert.Throws<ArgumentOutOfRangeException>(() => new GlobalData(SettingsOverrides.Empty, [], [], mcpEnabled: true));

        node["settings"]!["mcpEnabled"] = true;
        node["settings"]!["mcpPort"] = 0;
        File.WriteAllText(path, node.ToJsonString());
        Assert.Throws<ArgumentOutOfRangeException>(() => storage.LoadApplication(path));
    }

    [Theory]
    [InlineData("\"invalid\"")]
    [InlineData("null")]
    public void SessionTabsDefaultIsOmittedAndInvalidValuesAreRejected(string value)
    {
        string path = PathFor("session-tabs.json");
        ApplicationData state = new(new(SettingsOverrides.Empty, [], []), new([]));
        storage.SaveApplication(path, state);
        JsonNode node = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.False(node["settings"]!.AsObject().ContainsKey("showSessionTabs"));
        Assert.False(storage.LoadApplication(path).Settings.ShowSessionTabs);

        node["settings"]!["showSessionTabs"] = JsonNode.Parse(value);
        string invalid = node.ToJsonString();
        File.WriteAllText(path, invalid);
        Assert.Throws<JsonException>(() => storage.LoadApplication(path));
        Assert.Throws<JsonException>(() => storage.SaveApplication(path, state));
        Assert.Equal(invalid, File.ReadAllText(path));
    }

    [Theory]
    [InlineData("\"invalid\"")]
    [InlineData("null")]
    public void ModernVisualStylesDefaultIsOmittedAndInvalidValuesAreRejected(string value)
    {
        string path = PathFor("appearance.json");
        ApplicationData state = new(new(SettingsOverrides.Empty, [], []), new([]));
        storage.SaveApplication(path, state);
        JsonNode node = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.False(node["settings"]!.AsObject().ContainsKey("useModernVisualStyles"));
        Assert.False(storage.LoadApplication(path).Settings.UseModernVisualStyles);

        node["settings"]!["useModernVisualStyles"] = JsonNode.Parse(value);
        string invalid = node.ToJsonString();
        File.WriteAllText(path, invalid);
        Assert.Throws<JsonException>(() => storage.LoadApplication(path));
        Assert.Throws<JsonException>(() => storage.SaveApplication(path, state));
        Assert.Equal(invalid, File.ReadAllText(path));
    }

    [Fact]
    public void SessionStateRoundTripsAndDoesNotOverwriteInvalidOrFutureFiles()
    {
        string path = PathFor("application.json");
        RememberedConnection first = new(Guid.NewGuid(), Guid.NewGuid());
        RememberedConnection second = new(Guid.NewGuid(), Guid.NewGuid());
        WindowPlacement placement = new(-1200, 40, 1000, 700, true);
        GlobalData settings = new(SettingsOverrides.Empty, [], []);
        storage.SaveApplication(path, new(settings, new([first, second], placement, treeWidth: 315)));
        SessionData loaded = storage.LoadApplication(path).Session;
        Assert.Equal([first, second], loaded.Connections);
        Assert.Equal(placement, loaded.MainWindow);
        Assert.Equal(315, loaded.TreeWidth);
        WindowPlacement normal = new(50, 80, 900, 600, false);
        storage.SaveApplication(path, new(settings, new([], normal)));
        Assert.Equal(normal, storage.LoadApplication(path).Session.MainWindow);
        storage.SaveApplication(path, new(settings, new([])));
        Assert.Empty(storage.LoadApplication(path).Session.Connections);
        Assert.Throws<ArgumentException>(() => new SessionData([first, first]));
        Assert.Empty(storage.LoadApplication(path).Session.Connections);

        JsonNode malformed = JsonNode.Parse(File.ReadAllText(path))!;
        malformed["session"]!["connections"] = JsonNode.Parse("[{}]");
        string invalid = malformed.ToJsonString();
        File.WriteAllText(path, invalid);
        Assert.Throws<JsonException>(() => storage.LoadApplication(path));
        Assert.Throws<JsonException>(() => storage.SaveApplication(path, new(settings, new([first]))));
        Assert.Equal(invalid, File.ReadAllText(path));
        string future = "{\"version\":3,\"kind\":\"application\"}";
        File.WriteAllText(path, future);
        Assert.Throws<UnsupportedFileVersionException>(() => storage.LoadApplication(path));
        Assert.Throws<UnsupportedFileVersionException>(() => storage.SaveApplication(path, new(settings, new([]))));
        Assert.Equal(future, File.ReadAllText(path));
    }

    [Fact]
    public void SessionWindowIsOptionalButMalformedWindowIsRejectedWithoutOverwrite()
    {
        string path = PathFor("application.json");
        ApplicationData state = new(new(SettingsOverrides.Empty, [], []), new([]));
        storage.SaveApplication(path, state);
        Assert.Null(storage.LoadApplication(path).Session.MainWindow);
        Assert.Null(storage.LoadApplication(path).Session.TreeWidth);
        Assert.Throws<ArgumentOutOfRangeException>(() => new WindowPlacement(0, 0, 0, 500, false));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SessionData([], treeWidth: 0));

        JsonNode node = JsonNode.Parse(File.ReadAllText(path))!;
        node["session"]!["mainWindow"] = JsonNode.Parse("{\"x\":0,\"y\":0,\"width\":900,\"height\":600}");
        string missingField = node.ToJsonString();
        File.WriteAllText(path, missingField);
        Assert.Throws<JsonException>(() => storage.LoadApplication(path));
        Assert.Throws<JsonException>(() => storage.SaveApplication(path, state));
        Assert.Equal(missingField, File.ReadAllText(path));

        node["session"]!["mainWindow"] = JsonNode.Parse("{\"x\":0,\"y\":0,\"width\":900,\"height\":0,\"maximized\":false}");
        string invalidSize = node.ToJsonString();
        File.WriteAllText(path, invalidSize);
        Assert.Throws<ArgumentOutOfRangeException>(() => storage.LoadApplication(path));
        Assert.Throws<ArgumentOutOfRangeException>(() => storage.SaveApplication(path, state));
        Assert.Equal(invalidSize, File.ReadAllText(path));

        node["session"]!["mainWindow"] = null;
        node["session"]!["treeWidth"] = -1;
        string invalidTreeWidth = node.ToJsonString();
        File.WriteAllText(path, invalidTreeWidth);
        Assert.Throws<ArgumentOutOfRangeException>(() => storage.LoadApplication(path));
        Assert.Throws<ArgumentOutOfRangeException>(() => storage.SaveApplication(path, state));
        Assert.Equal(invalidTreeWidth, File.ReadAllText(path));
    }

    [Fact]
    public void SessionStateRejectsDuplicateAndInvalidIds()
    {
        string path = PathFor("application.json");
        Guid fileId = Guid.NewGuid();
        Guid entryId = Guid.NewGuid();
        string item = $"{{\"fileId\":\"{fileId}\",\"entryId\":\"{entryId}\"}}";
        storage.SaveApplication(path, new(new(SettingsOverrides.Empty, [], []), new([])));
        JsonNode node = JsonNode.Parse(File.ReadAllText(path))!;
        node["session"]!["connections"] = JsonNode.Parse($"[{item},{item}]");
        File.WriteAllText(path, node.ToJsonString());
        Assert.Throws<JsonException>(() => storage.LoadApplication(path));
        Assert.Throws<ArgumentException>(() => new RememberedConnection(Guid.Empty, entryId));
        Assert.Throws<ArgumentException>(() => new RememberedConnection(fileId, Guid.Empty));
    }

    [Fact]
    public void DeepJsonRoundTripsBeyondDefaultParserDepth()
    {
        ConnectionEntry entry = new(Guid.NewGuid(), "Server", ConnectionType.Rdp, "server");
        ConnectionGroup tree = new(Guid.NewGuid(), "Leaf", [entry]);
        for (int i = 0; i < 80; i++)
        {
            tree = Branch(tree);
        }

        ConnectionDocument document = new(Guid.NewGuid(), "File", [tree]);
        string path = PathFor("deep.json");
        storage.SaveConnection(path, new(document, []));
        Assert.Equal(entry.Host, storage.LoadConnection(path).Document.FindEntry(entry.Id).Host);
    }

    [Fact]
    public void GroupJsonRoundTripsAndRejectsMalformedDescendantsWithoutOverwrite()
    {
        string path = PathFor("tree.json");
        ConnectionEntry entry = new(Guid.NewGuid(), "Server", ConnectionType.Rdp, "server");
        ConnectionGroup leaf = new(Guid.NewGuid(), "Leaf", [entry]);
        ConnectionDocument document = new(Guid.NewGuid(), "File", [Branch(Branch(leaf))]);
        storage.SaveConnection(path, new(document, []));
        Assert.Equal(JsonFileStorage.CurrentVersion, JsonNode.Parse(File.ReadAllText(path))!["version"]!.GetValue<int>());
        Assert.Equal(entry.Host, storage.LoadConnection(path).Document.FindEntry(entry.Id).Host);
        JsonNode node = JsonNode.Parse(File.ReadAllText(path))!;
        JsonNode child = node["groups"]![0]!["groups"]![0]!["groups"]![0]!;
        child["entries"]![0]!.AsObject().Remove("host");
        string invalid = node.ToJsonString();
        File.WriteAllText(path, invalid);
        Assert.Throws<JsonException>(() => storage.LoadConnection(path));
        Assert.Throws<JsonException>(() => storage.SaveConnection(path, new(document, [])));
        Assert.Equal(invalid, File.ReadAllText(path));
    }

    [Fact]
    public void ConnectionFilesRoundTripTypedOverridesReferencesAndProtectedSecrets()
    {
        Guid fileId = Guid.NewGuid();
        SecretReference secretId = new(Guid.NewGuid(), fileId);
        ProfileReference missingProfile = new(Guid.NewGuid());
        CredentialProfile profile = new(Guid.NewGuid(), "Profile", secretId);
        ProtectedSecret secret = new(secretId, SecretKind.UsernamePassword, "Password", "provider-v1", [1, 2, 3], "user", "domain");
        ProtectedSecret memoryOnly = new(new(Guid.NewGuid(), fileId), SecretKind.GatewayToken, "Token");
        RdpLocalResourcesSettings resources = new(RdpSoundPlayback.Local, true, RdpKeyboardCombinations.FullScreenOnly,
            true, false, true, false, true, true, RdpDriveRedirection.Selected, ["C:", "D:"]);
        RdpSecuritySettings security = new(RdpServerAuthentication.DoNotConnect, true, false, RdpCredentialProtection.RestrictedAdmin);
        RdpGatewaySettings gateway = new(RdpGatewayUsage.Always, "gateway.example", RdpGatewayCredentials.Profile, missingProfile);
        ConnectionEntry entry = new(Guid.NewGuid(), "Server", ConnectionType.Rdp, "server.example", new([security], new(null)), "note");
        ConnectionGroup group = new(Guid.NewGuid(), "Group", [entry], new([gateway, resources]));
        ConnectionDocument document = new(fileId, "File", [group], new([new RdpConnectionSettings(3390, "app", "dir", "cookie", true)]), [profile]);
        string path = PathFor("first.json");
        storage.SaveConnection(path, new(document, [secret, memoryOnly]));
        ConnectionFileData loaded = storage.LoadConnection(path);
        ConnectionWorkspace workspace = new([loaded.Document]);
        Assert.Equal(fileId, loaded.Document.Id);
        Assert.Equal("note", Assert.Single(Assert.Single(loaded.Document.Groups).Entries).Notes);
        Assert.Equal(3390, workspace.ResolveSection<RdpConnectionSettings>(fileId, entry.Id)!.Value.Port);
        Assert.True(workspace.ResolveSection<RdpConnectionSettings>(fileId, entry.Id)!.Value.ConnectToAdministerServer);
        Assert.Equal(["C:", "D:"], workspace.ResolveSection<RdpLocalResourcesSettings>(fileId, entry.Id)!.Value.SelectedDrives);
        Assert.True(workspace.ResolveSection<RdpLocalResourcesSettings>(fileId, entry.Id)!.Value.WebAuthn);
        Assert.Equal(RdpCredentialProtection.RestrictedAdmin, workspace.ResolveSection<RdpSecuritySettings>(fileId, entry.Id)!.Value.CredentialProtection);
        Assert.Null(workspace.ResolveCredentials(fileId, entry.Id)!.Value.Reference);
        Assert.Equal(missingProfile, Assert.Single(workspace.FindMissingProfiles()).Reference);
        Assert.Equal(secretId, Assert.Single(loaded.Document.Profiles).Secret);
        Assert.Equal("provider-v1", loaded.Secrets[0].ProviderId);
        Assert.Equal(new byte[] { 1, 2, 3 }, loaded.Secrets[0].GetCiphertext());
        Assert.Null(loaded.Secrets[1].GetCiphertext());
        Assert.True(loaded.Secrets[1].IsMemoryOnly);
        Assert.Contains("rdp-local-resources", File.ReadAllText(path));
    }

    [Fact]
    public void VersionOneConnectionFileRetainsItsCompleteJsonContract()
    {
        const string original = """
            {
              "version": 1, "kind": "connections",
              "id": "00000000-0000-0000-0000-000000000001", "name": "File",
              "overrides": {
                "credentials": null,
                "sections": [
                  { "kind": "rdp-connection", "value": { "port": 3390, "startProgram": "app", "workingDirectory": "dir", "loadBalanceInfo": "cookie" } },
                  { "kind": "rdp-gateway", "value": { "usage": "Always", "hostname": "gateway", "credentials": "Profile", "profile": { "profileId": "00000000-0000-0000-0000-000000000002", "fileId": null } } },
                  { "kind": "rdp-local-resources", "value": { "soundPlayback": "Local", "recordAudio": true, "keyboardCombinations": "FullScreenOnly", "clipboard": true, "smartCards": false, "webAuthn": true, "ports": false, "location": true, "printers": true, "drives": "Selected", "selectedDrives": ["C:", "D:"] } },
                  { "kind": "rdp-security", "value": { "serverAuthentication": "DoNotConnect", "enableCredSsp": true, "useWebAccount": false, "credentialProtection": "RestrictedAdmin" } }
                ]
              },
              "profiles": [{ "id": "00000000-0000-0000-0000-000000000002", "name": "Profile", "secret": { "id": "00000000-0000-0000-0000-000000000003", "fileId": "00000000-0000-0000-0000-000000000001" } }],
              "secrets": [{ "reference": { "id": "00000000-0000-0000-0000-000000000003", "fileId": "00000000-0000-0000-0000-000000000001" }, "kind": "UsernamePassword", "name": "Password", "providerId": "provider-v1", "ciphertext": "AQID", "username": "user", "domain": "domain" }],
              "groups": [{ "id": "00000000-0000-0000-0000-000000000004", "name": "Group", "overrides": { "credentials": null, "sections": [] },
                "entries": [{ "id": "00000000-0000-0000-0000-000000000005", "name": "Server", "connectionType": "Rdp", "host": "example", "overrides": { "credentials": { "reference": null }, "sections": [] }, "notes": "note" }] }]
            }
            """;
        string input = PathFor("connection-v1.json");
        File.WriteAllText(input, original);

        ConnectionFileData loaded = new JsonFileStorage().LoadConnection(input);
        Assert.Equal(3390, loaded.Document.Overrides.GetSection<RdpConnectionSettings>()!.Port);
        Assert.Equal(["C:", "D:"], loaded.Document.Overrides.GetSection<RdpLocalResourcesSettings>()!.SelectedDrives);
        Assert.Equal(new byte[] { 1, 2, 3 }, Assert.Single(loaded.Secrets).GetCiphertext());
        Assert.Null(Assert.Single(loaded.Document.Groups).Color);
        storage.SaveConnection(input, loaded);
        JsonNode expected = JsonNode.Parse(original)!;
        expected["version"] = 2;
        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(File.ReadAllText(input))));
        Assert.Equal(loaded.Document.Id, storage.LoadConnection(input).Document.Id);
    }

    [Fact]
    public void VersionOneApplicationFileRetainsItsCompleteJsonContract()
    {
        const string original = """
            {
              "version": 1, "kind": "application",
              "settings": {
                "defaults": { "credentials": { "reference": { "profileId": "00000000-0000-0000-0000-000000000001", "fileId": null } }, "sections": [] },
                "profiles": [{ "id": "00000000-0000-0000-0000-000000000001", "name": "Profile", "secret": null }],
                "secrets": [{ "reference": { "id": "00000000-0000-0000-0000-000000000002", "fileId": null }, "kind": "GatewayToken", "name": "Token", "providerId": null, "ciphertext": null, "username": null, "domain": null }]
              },
              "session": { "openFiles": ["C:\\YACMan\\one.json", "C:\\YACMan\\two.json"], "connections": [], "mainWindow": null, "treeWidth": null }
            }
            """;
        string input = PathFor("global-v1.json");
        File.WriteAllText(input, original);

        ApplicationData loaded = new JsonFileStorage().LoadApplication(input);
        Assert.Equal(2, loaded.Session.OpenFiles.Count);
        Assert.True(Assert.Single(loaded.Settings.Secrets).IsMemoryOnly);
        Assert.False(loaded.Settings.McpEnabled);
        Assert.Equal(0, loaded.Settings.McpPort);
        Assert.Equal(McpApprovalMode.ApproveEveryCall, loaded.Settings.McpApprovalMode);
        storage.SaveApplication(input, loaded);
        JsonNode expected = JsonNode.Parse(original)!;
        expected["version"] = 2;
        expected["settings"]!["mcpAllowedTools"] = JsonSerializer.SerializeToNode(McpToolIds.ReadOnly);
        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(File.ReadAllText(input))));
        Assert.Equal(loaded.Session.OpenFiles, storage.LoadApplication(input).Session.OpenFiles);
    }

    [Fact]
    public void VersionOneFilesWithMcpSettingsKeepThemWhenUpgraded()
    {
        string applicationPath = PathFor("mcp-application-v1.json");
        string connectionPath = PathFor("mcp-connection-v1.json");
        ApplicationData application = new(new(SettingsOverrides.Empty, [], [], mcpEnabled: true, mcpPort: 5099,
            mcpApprovalMode: McpApprovalMode.ApproveChanges), new([]));
        ConnectionDocument document = new(Guid.NewGuid(), "File", [], new([new McpAccessSettings(true, [McpToolIds.RunCommand])]));
        storage.SaveApplication(applicationPath, application);
        storage.SaveConnection(connectionPath, new(document, []));
        foreach (string path in new[] { applicationPath, connectionPath })
        {
            JsonNode node = JsonNode.Parse(File.ReadAllText(path))!;
            node["version"] = 1;
            File.WriteAllText(path, node.ToJsonString());
        }

        ApplicationData loadedApplication = storage.LoadApplication(applicationPath);
        ConnectionFileData loadedConnection = storage.LoadConnection(connectionPath);
        storage.SaveApplication(applicationPath, loadedApplication);
        storage.SaveConnection(connectionPath, loadedConnection);

        Assert.Equal(2, JsonNode.Parse(File.ReadAllText(applicationPath))!["version"]!.GetValue<int>());
        Assert.Equal(2, JsonNode.Parse(File.ReadAllText(connectionPath))!["version"]!.GetValue<int>());
        GlobalData settings = storage.LoadApplication(applicationPath).Settings;
        Assert.True(settings.McpEnabled);
        Assert.Equal(5099, settings.McpPort);
        Assert.Equal(McpApprovalMode.ApproveChanges, settings.McpApprovalMode);
        McpAccessSettings access = storage.LoadConnection(connectionPath).Document.Overrides.GetSection<McpAccessSettings>()!;
        Assert.True(access.McpVisible);
        Assert.Equal([McpToolIds.RunCommand], access.AllowedToolIds);
    }

    [Fact]
    public void InvalidGroupColorIsRejectedWithoutOverwriting()
    {
        string path = PathFor("group-color.json");
        ConnectionDocument document = new(Guid.NewGuid(), "File", [new ConnectionGroup(Guid.NewGuid(), "Group", [])]);
        storage.SaveConnection(path, new(document, []));
        JsonNode node = JsonNode.Parse(File.ReadAllText(path))!;
        node["groups"]![0]!["color"] = "Invalid";
        string invalid = node.ToJsonString();
        File.WriteAllText(path, invalid);
        Assert.Throws<JsonException>(() => storage.LoadConnection(path));
        Assert.Throws<JsonException>(() => storage.SaveConnection(path, new(document, [])));
        Assert.Equal(invalid, File.ReadAllText(path));
    }

    [Theory]
    [InlineData("credentials")]
    [InlineData("sections-null")]
    [InlineData("port")]
    [InlineData("startProgram")]
    [InlineData("profile-secret")]
    [InlineData("entry-notes")]
    [InlineData("entry-overrides-null")]
    [InlineData("section-unknown")]
    [InlineData("group-unknown")]
    [InlineData("numeric-enum")]
    public void InvalidModelFieldsAreRejectedWithoutOverwriting(string mutation)
    {
        string path = PathFor("strict.json");
        ConnectionEntry entry = new(Guid.NewGuid(), "Server", ConnectionType.Rdp, "example");
        ConnectionDocument document = new(Guid.NewGuid(), "File", [new ConnectionGroup(Guid.NewGuid(), "Group", [entry])],
            new([new RdpConnectionSettings(3389)]), [new CredentialProfile(Guid.NewGuid(), "Profile")]);
        storage.SaveConnection(path, new(document, []));
        JsonNode node = JsonNode.Parse(File.ReadAllText(path))!;
        JsonObject settings = node["overrides"]!.AsObject();
        JsonObject section = settings["sections"]![0]!["value"]!.AsObject();
        JsonObject savedEntry = node["groups"]![0]!["entries"]![0]!.AsObject();
        switch (mutation)
        {
            case "credentials": settings.Remove("credentials"); break;
            case "sections-null": settings["sections"] = null; break;
            case "port": section.Remove("port"); break;
            case "startProgram": section.Remove("startProgram"); break;
            case "profile-secret": node["profiles"]![0]!.AsObject().Remove("secret"); break;
            case "entry-notes": savedEntry.Remove("notes"); break;
            case "entry-overrides-null": savedEntry["overrides"] = null; break;
            case "section-unknown": section["future"] = true; break;
            case "group-unknown": node["groups"]![0]!["future"] = true; break;
            case "numeric-enum": savedEntry["connectionType"] = 0; break;
            default: throw new InvalidOperationException("Unknown test mutation.");
        }
        string invalid = node.ToJsonString();
        File.WriteAllText(path, invalid);
        Assert.Throws<JsonException>(() => new JsonFileStorage().LoadConnection(path));
        Assert.Throws<JsonException>(() => storage.SaveConnection(path, new(document, [])));
        Assert.Equal(invalid, File.ReadAllText(path));
    }

    [Fact]
    public void InvalidDirectlySerializedSettingsStillRunModelValidation()
    {
        string path = PathFor("invalid-port.json");
        ApplicationData state = new(new(new([new RdpConnectionSettings(3389)]), [], []), new([]));
        storage.SaveApplication(path, state);
        JsonNode node = JsonNode.Parse(File.ReadAllText(path))!;
        node["settings"]!["defaults"]!["sections"]![0]!["value"]!["port"] = 0;
        string invalid = node.ToJsonString();
        File.WriteAllText(path, invalid);

        Assert.Throws<ArgumentOutOfRangeException>(() => storage.LoadApplication(path));
        Assert.Throws<ArgumentOutOfRangeException>(() => storage.SaveApplication(path, state));
        Assert.Equal(invalid, File.ReadAllText(path));
    }

    [Fact]
    public void GlobalAndMultipleConnectionFilesRemainIndependent()
    {
        string firstPath = PathFor("one.json");
        string secondPath = PathFor("two.json");
        ConnectionDocument first = new(Guid.NewGuid(), "One", []);
        ConnectionDocument second = new(Guid.NewGuid(), "Two", []);
        storage.SaveConnection(firstPath, new(first, []));
        storage.SaveConnection(secondPath, new(second, []));
        SecretReference reference = new(Guid.NewGuid());
        ProtectedSecret secret = new(reference, SecretKind.UsernamePassword, "Global", "dpapi-current-user-v1", [8, 9]);
        CredentialProfile profile = new(Guid.NewGuid(), "Global profile", reference);
        string globalPath = PathFor("global.json");
        storage.SaveApplication(globalPath, new(new(new([new RdpConnectionSettings(3392)], new(new ProfileReference(profile.Id))),
            [profile], [secret]), new([], openFiles: [firstPath, secondPath])));
        ApplicationData application = storage.LoadApplication(globalPath);
        GlobalData global = application.Settings;
        ConnectionWorkspace workspace = new(application.Session.OpenFiles.Select(path => storage.LoadConnection(path).Document), global.Defaults, global.Profiles);
        Assert.Equal([firstPath, secondPath], application.Session.OpenFiles);
        Assert.Equal(2, workspace.Files.Count);
        Assert.Equal(3392, workspace.ResolveSection<RdpConnectionSettings>(second.Id, null)!.Value.Port);
        Assert.Equal(reference, Assert.Single(global.Profiles).Secret);
        Assert.Equal(new byte[] { 8, 9 }, Assert.Single(global.Secrets).GetCiphertext());
    }

    [Fact]
    public async Task SecretStoreSnapshotPersistsCiphertextButNotPromptedSessionValues()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        DpapiSecretProtector protector = new();
        using SecretStore secrets = new([protector]);
        SecretReference persistent = new(Guid.NewGuid());
        SecretReference memoryOnly = new(Guid.NewGuid());
        using SecretValue value = new("not-for-plaintext-json"u8);
        ProtectedSecret encrypted = secrets.Protect(persistent, SecretKind.UsernamePassword, "Saved", protector.Id, value);
        secrets.Add(encrypted);
        secrets.Add(new(memoryOnly, SecretKind.GatewayToken, "Session"));
        using SecretValue? prompted = await secrets.ResolveAsync(memoryOnly, (request, token) => ValueTask.FromResult<SecretValue?>(new SecretValue("session-only-token"u8)), TestContext.Current.CancellationToken);
        string path = PathFor("global.json");
        storage.SaveApplication(path, new(new(SettingsOverrides.Empty, [], secrets.Snapshot()), new([])));
        string json = File.ReadAllText(path);
        Assert.DoesNotContain("not-for-plaintext-json", json);
        Assert.DoesNotContain("session-only-token", json);
        GlobalData loaded = storage.LoadApplication(path).Settings;
        Assert.Equal(encrypted.GetCiphertext(), loaded.Secrets.Single(secret => secret.Reference == persistent).GetCiphertext());
        Assert.Null(loaded.Secrets.Single(secret => secret.Reference == memoryOnly).GetCiphertext());
        using SecretStore restored = new([protector]);
        foreach (ProtectedSecret record in loaded.Secrets)
        {
            restored.Add(record);
        }

        using SecretValue? roundTrip = await restored.ResolveAsync(persistent, (request, token) => throw new InvalidOperationException("Unexpected prompt."), TestContext.Current.CancellationToken);
        Assert.Equal(value.Bytes.ToArray(), roundTrip!.Bytes.ToArray());
    }

    [Fact]
    public void RestoreReopensAvailableFilesAndReportsFailuresWithoutDroppingPaths()
    {
        string existing = PathFor("existing.json");
        string missing = PathFor("missing.json");
        string future = PathFor("future.json");
        string globalPath = PathFor("global.json");
        ConnectionDocument file = new(Guid.NewGuid(), "File", []);
        ProtectedSecret secret = new(new(file.Id, file.Id), SecretKind.GatewayToken, "Token");
        storage.SaveConnection(existing, new(file, [secret]));
        File.WriteAllText(future, "{\"version\":999,\"kind\":\"connections\"}");
        storage.SaveApplication(globalPath, new(new(SettingsOverrides.Empty, [], []), new([], openFiles: [existing, missing, future])));
        WorkspaceRestoreResult result = new WorkspaceRestore(storage).Restore(globalPath);
        Assert.Equal(file.Id, Assert.Single(result.Workspace.Files).Id);
        Assert.Equal(secret.Reference, Assert.Single(result.Secrets).Reference);
        Assert.Equal(2, result.Failures.Count);
        Assert.Equal(missing, result.Failures[0].Path);
        Assert.IsType<UnsupportedFileVersionException>(result.Failures[1].Error);
        storage.SaveApplication(globalPath, result.Application);
        Assert.Equal([existing, missing, future], storage.LoadApplication(globalPath).Session.OpenFiles);
    }

    [Theory]
    [InlineData(true, 3)]
    [InlineData(false, 3)]
    [InlineData(true, 999)]
    [InlineData(false, 999)]
    public void NewerVersionCannotBeOpenedOrOverwritten(bool connection, int version)
    {
        string path = PathFor("future.json");
        string kind = connection ? "connections" : "application";
        string original = $$"""{"version":{{version}},"kind":"{{kind}}","future":true}""";
        File.WriteAllText(path, original);
        UnsupportedFileVersionException loadError;
        UnsupportedFileVersionException saveError;
        if (connection)
        {
            loadError = Assert.Throws<UnsupportedFileVersionException>(() => storage.LoadConnection(path));
            saveError = Assert.Throws<UnsupportedFileVersionException>(() => storage.SaveConnection(path, new(new ConnectionDocument(Guid.NewGuid(), "File", []), [])));
        }
        else
        {
            loadError = Assert.Throws<UnsupportedFileVersionException>(() => storage.LoadApplication(path));
            saveError = Assert.Throws<UnsupportedFileVersionException>(() => storage.SaveApplication(path, new(new(SettingsOverrides.Empty, [], []), new([]))));
        }
        Assert.Equal(version, loadError.Version);
        Assert.Equal(JsonFileStorage.CurrentVersion, loadError.SupportedVersion);
        Assert.Equal(version, saveError.Version);
        Assert.Equal(JsonFileStorage.CurrentVersion, saveError.SupportedVersion);
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Fact]
    public void UnknownOrMalformedDataCannotBeSilentlyOverwritten()
    {
        string path = PathFor("bad.json");
        ApplicationData state = new(new(SettingsOverrides.Empty, [], []), new([]));
        storage.SaveApplication(path, state);
        JsonNode json = JsonNode.Parse(File.ReadAllText(path))!;
        json["settings"]!["defaults"]!["sections"]!.AsArray().Add(JsonNode.Parse("{\"kind\":\"future-section\",\"value\":{}}"));
        string original = json.ToJsonString();
        File.WriteAllText(path, original);
        Assert.Throws<JsonException>(() => storage.LoadApplication(path));
        Assert.Throws<JsonException>(() => storage.SaveApplication(path, state));
        Assert.Equal(original, File.ReadAllText(path));
        File.WriteAllText(path, "{\"version\":1,\"version\":1,\"kind\":\"application\"}");
        Assert.Throws<JsonException>(() => storage.LoadApplication(path));
        File.WriteAllText(path, "{\"version\":\"1\",\"kind\":\"application\"}");
        Assert.Throws<JsonException>(() => storage.LoadApplication(path));
        File.WriteAllText(path, "{\"version\":1,\"kind\":\"connections\",\"groups\":{}}");
        Assert.Throws<JsonException>(() => storage.LoadConnection(path));
    }

    [Fact]
    public void ExistingFileOfAnotherKindIsNotOverwritten()
    {
        string path = PathFor("application.json");
        storage.SaveApplication(path, new(new(SettingsOverrides.Empty, [], []), new([])));
        string original = File.ReadAllText(path);
        Assert.Throws<JsonException>(() => storage.SaveConnection(path, new(new ConnectionDocument(Guid.NewGuid(), "File", []), [])));
        Assert.Equal(original, File.ReadAllText(path));
        Assert.Throws<ArgumentException>(() => new SessionData([], openFiles: ["relative.json"]));
    }

    [Fact]
    public void WrongSecretScopeAndDuplicateSecretsAreRejected()
    {
        ConnectionDocument file = new(Guid.NewGuid(), "File", []);
        ProtectedSecret global = new(new SecretReference(Guid.NewGuid()), SecretKind.GatewayToken, "Token");
        Assert.Throws<ArgumentException>(() => new ConnectionFileData(file, [global]));
        Assert.Throws<ArgumentException>(() => new GlobalData(SettingsOverrides.Empty, [], [global, global]));
    }
}
