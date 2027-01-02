using System.Text.Json;
using Xunit;
using YACMan.Core.ConnectionSettings.Mcp;
using YACMan.Core.ConnectionSettings.Rdp;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;
using YACMan.Core.Storage;

namespace YACMan.Core.Tests;

public sealed class WorkspaceSessionTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "YACManSessionTests-" + Guid.NewGuid().ToString("N"));
    private readonly JsonFileStorage storage = new();
    private readonly Protector protector = new();

    public WorkspaceSessionTests() => Directory.CreateDirectory(directory);
    public void Dispose() => Directory.Delete(directory, recursive: true);
    private string PathFor(string name) => Path.Combine(directory, name);
    private SecretStore NewStore() => new([protector]);

    [Fact]
    public void WhatsNewSettingsSurviveUnrelatedUpdatesAndReload()
    {
        string path = PathFor("whats-new.json");
        using SecretStore secrets = NewStore();
        WorkspaceSession session = WorkspaceSession.Load(path, storage, secrets);
        Assert.False(session.HadApplicationStateAtStartup);
        Assert.Null(session.LastWhatsNewVersion);
        Assert.False(session.SuppressWhatsNew);
        session.UpdateWhatsNew(true, "1.4.0");
        session.UpdateServerSortOrder(ServerSortOrder.Status);
        session.UpdateMcpSettings(true, 5099);
        session.UpdateGlobalSettings(SettingsOverrides.Empty);
        session.SaveApplication();

        using SecretStore restoredSecrets = NewStore();
        WorkspaceSession restored = WorkspaceSession.Load(path, storage, restoredSecrets);
        Assert.True(restored.HadApplicationStateAtStartup);
        Assert.True(restored.SuppressWhatsNew);
        Assert.Equal("1.4.0", restored.LastWhatsNewVersion);
        restored.UpdateOptions(restored.ServerSortOrder, null, null, false, suppressWhatsNew: false);
        Assert.False(storage.LoadApplication(path).Settings.SuppressWhatsNew);
        Assert.Equal("1.4.0", storage.LoadApplication(path).Settings.LastWhatsNewVersion);
    }

    [Fact]
    public void ExistingStateWithoutWhatsNewVersionIsRecognized()
    {
        string path = PathFor("legacy.json");
        storage.SaveApplication(path, new(new(SettingsOverrides.Empty, [], []), new([])));
        using SecretStore secrets = NewStore();
        WorkspaceSession session = WorkspaceSession.Load(path, storage, secrets);
        Assert.True(session.HadApplicationStateAtStartup);
        Assert.Null(session.LastWhatsNewVersion);
        Assert.False(session.SuppressWhatsNew);
    }

    [Fact]
    public void WhatsNewSaveFailureDoesNotAcknowledgeVersionOrChangePreference()
    {
        string path = PathFor("failed-whats-new.json");
        using SecretStore secrets = NewStore();
        WorkspaceSession session = WorkspaceSession.Load(path, storage, secrets);
        session.UpdateWhatsNew(false, "1.3.0");
        File.WriteAllText(path, "invalid data");

        Assert.ThrowsAny<JsonException>(() => session.UpdateWhatsNew(true, "1.4.0"));
        Assert.False(session.SuppressWhatsNew);
        Assert.Equal("1.3.0", session.LastWhatsNewVersion);
        Assert.Equal("invalid data", File.ReadAllText(path));
    }

    [Fact]
    public void GlobalMcpToolsSurviveUnrelatedSettingsUpdatesAndReload()
    {
        string path = PathFor("global-tools.json");
        using SecretStore secrets = NewStore();
        WorkspaceSession session = WorkspaceSession.Load(path, storage, secrets);
        Assert.Equal(McpToolIds.ReadOnly, session.McpAllowedTools);
        string[] allowed = [McpToolIds.ReadConnectionTree, McpToolIds.ReadFile, McpToolIds.RunCommand];
        session.UpdateMcpSettings(false, 0, allowedTools: allowed);
        session.UpdateServerSortOrder(ServerSortOrder.Status);
        session.UpdateMcpSettings(true, 5099);
        session.SaveApplication();
        Assert.Equal(allowed, session.McpAllowedTools);
        Assert.Equal(allowed, storage.LoadApplication(path).Settings.McpAllowedTools);
    }

    [Fact]
    public void ConnectionFileRoundTripsAndRestores()
    {
        string path = PathFor("connections.yacman");
        string applicationPath = PathFor("application.json");
        Guid fileId;
        using (SecretStore secrets = NewStore())
        {
            WorkspaceSession session = WorkspaceSession.Load(applicationPath, storage, secrets);
            session.Create(path);
            fileId = Assert.Single(session.Files).Document.Id;
            session.SaveApplication();
        }

        using SecretStore restoredSecrets = NewStore();
        WorkspaceSession restored = WorkspaceSession.Load(applicationPath, storage, restoredSecrets);
        Assert.Equal(fileId, Assert.Single(restored.Files).Document.Id);
        Assert.Equal(path, Assert.Single(restored.Files).Path);
        Assert.Empty(restored.Failures);
    }

    [Fact]
    public void WorkspaceRestoresApplicationSettingsFilesSecretsAndFailures()
    {
        string applicationPath = PathFor("application.json");
        string connectionPath = PathFor("connections.yacman");
        string missingPath = PathFor("missing.yacman");
        ConnectionDocument document = new(Guid.NewGuid(), "File", []);
        ProtectedSecret globalSecret = new(new(Guid.NewGuid()), SecretKind.UsernamePassword, "Global");
        ProtectedSecret fileSecret = new(new(Guid.NewGuid(), document.Id), SecretKind.UsernamePassword, "File");
        storage.SaveConnection(connectionPath, new(document, [fileSecret]));
        storage.SaveApplication(applicationPath, new(new(SettingsOverrides.Empty, [], [globalSecret], useModernVisualStyles: true),
            new([], openFiles: [connectionPath, missingPath])));
        using SecretStore secrets = NewStore();
        WorkspaceSession restored = WorkspaceSession.Load(applicationPath, storage, secrets);
        const string invalid = "invalid data";
        File.WriteAllText(applicationPath, invalid);

        Assert.True(restored.UseModernVisualStyles);
        Assert.Equal(document.Id, Assert.Single(restored.Files).Document.Id);
        Assert.Equal(missingPath, Assert.Single(restored.Failures).Path);
        Assert.Contains(secrets.Snapshot(), secret => secret.Reference == globalSecret.Reference);
        Assert.Contains(secrets.Snapshot(), secret => secret.Reference == fileSecret.Reference);
        Assert.ThrowsAny<JsonException>(() => restored.SaveApplication());
        Assert.Equal(invalid, File.ReadAllText(applicationPath));
    }

    [Fact]
    public void MoveEntryWithinFilePreservesEntryAndTracksChanges()
    {
        using SecretStore secrets = NewStore();
        WorkspaceSession session = WorkspaceSession.Load(PathFor("global.json"), storage, secrets);
        ConnectionEntry entry = new(Guid.NewGuid(), "Server", ConnectionType.Ssh, "host", notes: "notes");
        ConnectionGroup source = new(Guid.NewGuid(), "Source", [entry]);
        ConnectionGroup destination = new(Guid.NewGuid(), "Destination", []);
        ConnectionDocument document = new(Guid.NewGuid(), "File", [source, destination]);
        storage.SaveConnection(PathFor("file.json"), new(document, []));
        session.Open(PathFor("file.json"));
        session.MoveEntry(document.Id, source.Id, entry.Id, document.Id, source.Id);
        Assert.False(session.IsDirty(document.Id));

        session.MoveEntry(document.Id, source.Id, entry.Id, document.Id, destination.Id);
        ConnectionDocument updated = Assert.Single(session.Files).Document;
        Assert.Empty(updated.FindGroup(source.Id).Entries);
        Assert.Equal("notes", Assert.Single(updated.FindGroup(destination.Id).Entries).Notes);
        Assert.True(session.IsDirty(document.Id));
        session.Save(document.Id);
        Assert.Equal(entry.Id, Assert.Single(storage.LoadConnection(PathFor("file.json")).Document.FindGroup(destination.Id).Entries).Id);
    }

    [Fact]
    public void CrossFileMovePreservesEntryAndInheritsDestinationSettings()
    {
        using SecretStore secrets = NewStore();
        WorkspaceSession session = WorkspaceSession.Load(PathFor("global.json"), storage, secrets);
        Guid sourceId = Guid.NewGuid();
        Guid destinationId = Guid.NewGuid();
        ProfileReference globalProfile = new(Guid.NewGuid());
        RdpGatewaySettings gateway = new(RdpGatewayUsage.Always, "gateway", RdpGatewayCredentials.Profile, globalProfile);
        ConnectionEntry entry = new(Guid.NewGuid(), "Server", ConnectionType.Rdp, "host",
            new([gateway], new(globalProfile)), "notes");
        ConnectionGroup source = new(Guid.NewGuid(), "Source", [entry], new([new RdpConnectionSettings(3391)]));
        ConnectionGroup destination = new(Guid.NewGuid(), "Destination", [], new([new RdpConnectionSettings(3392)]));
        storage.SaveConnection(PathFor("source.json"), new(new ConnectionDocument(sourceId, "Source", [source]), []));
        storage.SaveConnection(PathFor("destination.json"), new(new ConnectionDocument(destinationId, "Destination", [destination]), []));
        session.Open(PathFor("source.json"));
        session.Open(PathFor("destination.json"));
        ConnectionEntry original = session.Files[0].Document.FindEntry(entry.Id);

        session.MoveEntry(sourceId, source.Id, entry.Id, destinationId, destination.Id);
        Assert.True(session.IsDirty(sourceId));
        Assert.True(session.IsDirty(destinationId));
        Assert.Empty(session.Files[0].Document.FindGroup(source.Id).Entries);
        Assert.Same(original, session.Files[1].Document.FindEntry(entry.Id));
        Assert.Equal(3392, session.Workspace.ResolveSection<RdpConnectionSettings>(destinationId, entry.Id)!.Value.Port);
        Assert.Empty(session.Files[1].Document.Profiles);
        Assert.Empty(secrets.Snapshot());
        session.Save(destinationId);
        session.Save(sourceId);
        ConnectionEntry saved = storage.LoadConnection(PathFor("destination.json")).Document.FindEntry(entry.Id);
        Assert.Equal(globalProfile, saved.Overrides.Credentials!.Reference);
        Assert.Equal(globalProfile, saved.Overrides.GetSection<RdpGatewaySettings>()!.Profile);
        Assert.Equal("notes", saved.Notes);
        Assert.Empty(storage.LoadConnection(PathFor("source.json")).Document.FindGroup(source.Id).Entries);
    }

    [Theory]
    [InlineData("direct")]
    [InlineData("profile")]
    [InlineData("gateway-direct")]
    [InlineData("gateway-profile")]
    public void CrossFileMoveRejectsExplicitFileScopedCredentials(string kind)
    {
        using SecretStore secrets = NewStore();
        WorkspaceSession session = WorkspaceSession.Load(PathFor("global.json"), storage, secrets);
        Guid sourceId = Guid.NewGuid();
        Guid destinationId = Guid.NewGuid();
        SecretReference secret = new(Guid.NewGuid(), sourceId);
        ProfileReference profile = new(Guid.NewGuid(), sourceId);
        ProfileSelection? credentials = kind switch
        {
            "direct" => new(null, secret),
            "profile" => new(profile),
            _ => null
        };
        RdpGatewaySettings? gateway = kind switch
        {
            "gateway-direct" => new(RdpGatewayUsage.Always, "gateway", RdpGatewayCredentials.DirectPassword, directSecret: secret),
            "gateway-profile" => new(RdpGatewayUsage.Always, "gateway", RdpGatewayCredentials.Profile, profile),
            _ => null
        };
        ConnectionEntry entry = new(Guid.NewGuid(), "Server", ConnectionType.Rdp, "host",
            new(gateway is null ? [] : [gateway], credentials));
        ConnectionGroup source = new(Guid.NewGuid(), "Source", [entry]);
        ConnectionGroup destination = new(Guid.NewGuid(), "Destination", []);
        storage.SaveConnection(PathFor("source.json"), new(new ConnectionDocument(sourceId, "Source", [source]), []));
        storage.SaveConnection(PathFor("destination.json"), new(new ConnectionDocument(destinationId, "Destination", [destination]), []));
        session.Open(PathFor("source.json"));
        session.Open(PathFor("destination.json"));
        ConnectionDocument beforeSource = session.Files[0].Document;
        ConnectionDocument beforeDestination = session.Files[1].Document;

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => session.MoveEntry(sourceId, source.Id, entry.Id, destinationId, destination.Id));
        Assert.Contains("file-scoped", error.Message);
        Assert.Same(beforeSource, session.Files[0].Document);
        Assert.Same(beforeDestination, session.Files[1].Document);
        Assert.False(session.IsDirty(sourceId));
        Assert.False(session.IsDirty(destinationId));
        Assert.Empty(secrets.Snapshot());
    }

    [Fact]
    public void InvalidMovesLeaveBothDocumentsAndSecretsUnchanged()
    {
        using SecretStore secrets = NewStore();
        WorkspaceSession session = WorkspaceSession.Load(PathFor("global.json"), storage, secrets);
        Guid sourceId = Guid.NewGuid();
        Guid destinationId = Guid.NewGuid();
        SecretReference missing = new(Guid.NewGuid(), sourceId);
        ConnectionEntry entry = new(Guid.NewGuid(), "Server", ConnectionType.Rdp, "host", new(credentials: new(null, missing)));
        ConnectionGroup source = new(Guid.NewGuid(), "Source", [entry]);
        ConnectionGroup leaf = new(Guid.NewGuid(), "Leaf", []);
        ConnectionGroup branch = new(Guid.NewGuid(), "Branch", [], groups: [leaf]);
        storage.SaveConnection(PathFor("source.json"), new(new ConnectionDocument(sourceId, "Source", [source]), []));
        storage.SaveConnection(PathFor("destination.json"), new(new ConnectionDocument(destinationId, "Destination", [branch]), []));
        session.Open(PathFor("source.json"));
        session.Open(PathFor("destination.json"));
        ConnectionDocument beforeSource = session.Files[0].Document;
        ConnectionDocument beforeDestination = session.Files[1].Document;

        Assert.Throws<InvalidOperationException>(() => session.MoveEntry(sourceId, source.Id, entry.Id, destinationId, branch.Id));
        Assert.Throws<InvalidOperationException>(() => session.MoveEntry(sourceId, source.Id, entry.Id, destinationId, leaf.Id));
        Assert.Same(beforeSource, session.Files[0].Document);
        Assert.Same(beforeDestination, session.Files[1].Document);
        Assert.False(session.IsDirty(sourceId));
        Assert.False(session.IsDirty(destinationId));
        Assert.Empty(secrets.Snapshot());
    }

    [Fact]
    public void ImportNewCreatesOpensAndRestoresWithoutOverwriting()
    {
        string path = PathFor("import.json");
        string global = PathFor("global.json");
        using SecretStore secrets = NewStore();
        WorkspaceSession session = WorkspaceSession.Load(global, storage, secrets);
        Guid fileId = Guid.NewGuid();
        SecretReference reference = new(Guid.NewGuid(), fileId);
        ConnectionEntry entry = new(Guid.NewGuid(), "Server", ConnectionType.Rdp, "server", new(credentials: new(null, reference)));
        ConnectionDocument document = new(fileId, "Imported", [new ConnectionGroup(Guid.NewGuid(), "Group", [entry])]);
        ConnectionFileData data = new(document, [new ProtectedSecret(reference, SecretKind.UsernamePassword, "Imported", username: "alice")]);
        File.WriteAllText(path, "original");
        Assert.Throws<IOException>(() => session.ImportNew(path, data));
        Assert.Equal("original", File.ReadAllText(path));
        Assert.Empty(session.Files);
        Assert.Empty(secrets.Snapshot());
        File.Delete(path);
        session.ImportNew(path, data);
        Assert.Equal(fileId, Assert.Single(session.Files).Document.Id);
        Assert.False(session.IsDirty(fileId));
        Assert.Equal(reference, Assert.Single(secrets.Snapshot()).Reference);
        session.SaveApplication();
        using SecretStore restoredSecrets = NewStore();
        WorkspaceSession restored = WorkspaceSession.Load(global, storage, restoredSecrets);
        Assert.Equal("server", Assert.Single(restored.Files).Document.FindEntry(entry.Id).Host);
        Assert.Equal("alice", Assert.Single(restoredSecrets.Snapshot()).Username);
        Assert.Throws<InvalidOperationException>(() => session.ImportNew(PathFor("another.json"), data));
        Assert.False(File.Exists(PathFor("another.json")));
    }

    [Fact]
    public void UnchangedDocumentDoesNotRegisterSecretsOrBecomeDirty()
    {
        using SecretStore secrets = NewStore();
        WorkspaceSession session = WorkspaceSession.Load(PathFor("global.json"), storage, secrets);
        session.Create(PathFor("unchanged.json"));
        ConnectionDocument original = Assert.Single(session.Files).Document;
        ProtectedSecret secret = new(new(Guid.NewGuid(), original.Id), SecretKind.UsernamePassword, "Password");

        session.UpdateDocument(original);
        session.UpdateDocument(original, []);
        session.UpdateDocument(original, null);
        Assert.Throws<ArgumentException>(() => session.UpdateDocument(original, [secret]));
        Assert.Same(original, Assert.Single(session.Files).Document);
        Assert.False(session.IsDirty(original.Id));
        Assert.Empty(secrets.Snapshot());
    }

    [Fact]
    public void MultipleCredentialsAreRegisteredAndPersistedTogether()
    {
        string path = PathFor("batch.json");
        using SecretStore secrets = NewStore();
        WorkspaceSession session = WorkspaceSession.Load(PathFor("global.json"), storage, secrets);
        session.Create(path);
        ConnectionDocument original = Assert.Single(session.Files).Document;
        SecretReference password = new(Guid.NewGuid(), original.Id);
        SecretReference token = new(Guid.NewGuid(), original.Id);
        CredentialProfile profile = new(Guid.NewGuid(), "Gateway", token);
        ConnectionDocument updated = new(original.Id, original.Name, original.Groups,
            new(credentials: new(null, password)), [profile]);
        ProtectedSecret passwordSecret = new(password, SecretKind.UsernamePassword, "Password", "test", [1], username: "user");
        ProtectedSecret tokenSecret = new(token, SecretKind.GatewayToken, "Token", "test", [2]);

        session.UpdateDocument(updated, [passwordSecret, tokenSecret]);
        Assert.True(session.IsDirty(original.Id));
        session.Save(original.Id);
        ConnectionFileData loaded = storage.LoadConnection(path);
        Assert.Equal(password, loaded.Document.Overrides.Credentials!.DirectSecret);
        Assert.Equal(token, Assert.Single(loaded.Document.Profiles).Secret);
        Assert.Contains(loaded.Secrets, item => item.Reference == password && item.Kind == SecretKind.UsernamePassword);
        Assert.Contains(loaded.Secrets, item => item.Reference == token && item.Kind == SecretKind.GatewayToken);

        session.UpdateDocument(new(original.Id, original.Name, original.Groups));
        session.Save(original.Id);
        Assert.Empty(storage.LoadConnection(path).Secrets);
        Assert.Empty(secrets.Snapshot());
    }

    [Fact]
    public void InvalidOrConflictingBatchLeavesDocumentAndSecretsUnchanged()
    {
        using SecretStore secrets = NewStore();
        WorkspaceSession session = WorkspaceSession.Load(PathFor("global.json"), storage, secrets);
        session.Create(PathFor("batch-conflict.json"));
        ConnectionDocument original = Assert.Single(session.Files).Document;
        SecretReference password = new(Guid.NewGuid(), original.Id);
        SecretReference token = new(Guid.NewGuid(), original.Id);
        CredentialProfile profile = new(Guid.NewGuid(), "Gateway", token);
        ConnectionDocument updated = new(original.Id, original.Name, original.Groups,
            new(credentials: new(null, password)), [profile]);
        ProtectedSecret first = new(password, SecretKind.UsernamePassword, "Password", username: "user");
        ProtectedSecret second = new(token, SecretKind.GatewayToken, "Token");
        ProtectedSecret invalid = new(token, SecretKind.UsernamePassword, "Invalid");
        ProtectedSecret foreign = new(new(Guid.NewGuid(), Guid.NewGuid()), SecretKind.UsernamePassword, "Foreign");

        Assert.Throws<ArgumentException>(() => session.UpdateDocument(updated, [first, foreign]));
        Assert.Empty(secrets.Snapshot());
        Assert.Throws<ArgumentException>(() => session.UpdateDocument(updated, [first, first]));
        Assert.Empty(secrets.Snapshot());
        secrets.Add(second);
        Assert.Throws<ArgumentException>(() => session.UpdateDocument(updated, [first, invalid]));
        Assert.Same(original, Assert.Single(session.Files).Document);
        Assert.False(session.IsDirty(original.Id));
        Assert.Same(second, Assert.Single(secrets.Snapshot()));
    }

    [Fact]
    public void SharedDirectSecretSurvivesEditsAndFailedSaveUntilNoLongerUsed()
    {
        string path = PathFor("file.json");
        using SecretStore secrets = NewStore();
        WorkspaceSession session = WorkspaceSession.Load(PathFor("global.json"), storage, secrets);
        session.Create(path);
        ConnectionDocument document = Assert.Single(session.Files).Document;
        SecretReference reference = new(Guid.NewGuid(), document.Id);
        SettingsOverrides settings = new(credentials: new(null, reference));
        ConnectionEntry entry = new(Guid.NewGuid(), "Server", ConnectionType.Rdp, "server", settings);
        ConnectionGroup leaf = new(Guid.NewGuid(), "Leaf", [entry]);
        ConnectionGroup root = new(Guid.NewGuid(), "Branch", [], settings, groups: [leaf]);
        document = ConnectionDocumentEditor.AddGroup(document, root);
        session.UpdateDocument(document, [new(reference, SecretKind.UsernamePassword, "Password", "test", [1])]);
        session.Save(document.Id);
        document = ConnectionDocumentEditor.EditGroup(document, root.Id, root.Name, SettingsOverrides.Empty);
        session.UpdateDocument(document);
        session.Save(document.Id);
        Assert.Equal(reference, Assert.Single(storage.LoadConnection(path).Secrets).Reference);
        document = ConnectionDocumentEditor.DeleteGroup(document, leaf.Id);
        session.UpdateDocument(document);
        string original = File.ReadAllText(path);
        File.WriteAllText(path, "{\"version\":3,\"kind\":\"connections\"}");
        Assert.Throws<UnsupportedFileVersionException>(() => session.Save(document.Id));
        Assert.Equal(reference, Assert.Single(secrets.Snapshot()).Reference);
        File.WriteAllText(path, original);
        session.Save(document.Id);
        Assert.Empty(secrets.Snapshot());
        Assert.Empty(storage.LoadConnection(path).Secrets);
    }

    [Fact]
    public void MissingGlobalFileStartsEmptyAndSavesCurrentVersion()
    {
        string globalPath = Path.Combine(directory, "roaming", "global.json");
        using SecretStore secrets = NewStore();
        WorkspaceSession session = WorkspaceSession.Load(globalPath, storage, secrets);
        Assert.Empty(session.Files);
        session.Create(PathFor("new.json"));
        RememberedConnection connection = new(Assert.Single(session.Files).Document.Id, Guid.NewGuid());
        WindowPlacement placement = new(20, 30, 800, 600, true);
        session.CaptureSession = () => new([connection], placement, 320);
        session.SaveApplication();
        Assert.Equal(JsonFileStorage.CurrentVersion, System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(globalPath))!["version"]!.GetValue<int>());
        SessionData saved = storage.LoadApplication(globalPath).Session;
        Assert.Equal(PathFor("new.json"), Assert.Single(saved.OpenFiles));
        Assert.Equal(connection, Assert.Single(saved.Connections));
        Assert.Equal(placement, saved.MainWindow);
        Assert.Equal(320, saved.TreeWidth);
    }

    [Fact]
    public void McpApprovalModeSurvivesOtherGlobalChangesAndFailedSave()
    {
        string path = PathFor("approval-options.json");
        using SecretStore secrets = NewStore();
        WorkspaceSession session = WorkspaceSession.Load(path, storage, secrets);
        Assert.Equal(McpApprovalMode.ApproveEveryCall, session.McpApprovalMode);
        session.UpdateMcpSettings(false, 0, McpApprovalMode.ApproveChanges);
        session.UpdateOptions(ServerSortOrder.Status, null, null, false);
        session.UpdateGlobalSettings(SettingsOverrides.Empty);
        session.SaveProfile(null, new CredentialProfile(Guid.NewGuid(), "Profile", null));
        session.SaveApplication();
        Assert.Equal(McpApprovalMode.ApproveChanges, storage.LoadApplication(path).Settings.McpApprovalMode);
        session.UpdateMcpSettings(false, 0);
        Assert.Equal(McpApprovalMode.ApproveChanges, session.McpApprovalMode);
        File.WriteAllText(path, "{\"version\":3,\"kind\":\"application\"}");
        Assert.Throws<UnsupportedFileVersionException>(() => session.UpdateMcpSettings(false, 0, McpApprovalMode.NoApproval));
        Assert.Equal(McpApprovalMode.ApproveChanges, session.McpApprovalMode);
    }

    [Fact]
    public void TreeOptionsAreSavedAndSurviveOtherGlobalUpdatesAndFailedSave()
    {
        string path = PathFor("options.json");
        const int connectedColor = unchecked((int)0xFF2468AC);
        const int disconnectedColor = unchecked((int)0xFF8B5E3C);
        using SecretStore secrets = NewStore();
        WorkspaceSession session = WorkspaceSession.Load(path, storage, secrets);
        Assert.Equal(ServerSortOrder.Name, session.ServerSortOrder);
        Assert.False(session.UseModernVisualStyles);
        Assert.False(session.ShowSessionTabs);
        session.UpdateOptions(ServerSortOrder.Status, connectedColor, disconnectedColor, true, showSessionTabs: true);
        session.UpdateServerSortOrder(ServerSortOrder.Name);
        Assert.Equal(connectedColor, session.ConnectedIconColorArgb);
        Assert.Equal(disconnectedColor, session.DisconnectedIconColorArgb);
        Assert.True(session.UseModernVisualStyles);
        Assert.True(session.ShowSessionTabs);
        session.UpdateServerSortOrder(ServerSortOrder.Status);
        session.UpdateGlobalSettings(SettingsOverrides.Empty);
        session.SaveProfile(null, new CredentialProfile(Guid.NewGuid(), "Profile", null));
        session.SaveApplication();
        GlobalData saved = storage.LoadApplication(path).Settings;
        Assert.Equal(ServerSortOrder.Status, saved.ServerSortOrder);
        Assert.Equal(connectedColor, saved.ConnectedIconColorArgb);
        Assert.Equal(disconnectedColor, saved.DisconnectedIconColorArgb);
        Assert.True(saved.UseModernVisualStyles);
        Assert.True(saved.ShowSessionTabs);
        using SecretStore restoredSecrets = NewStore();
        WorkspaceSession restored = WorkspaceSession.Load(path, storage, restoredSecrets);
        Assert.Equal(ServerSortOrder.Status, restored.ServerSortOrder);
        Assert.Equal(connectedColor, restored.ConnectedIconColorArgb);
        Assert.Equal(disconnectedColor, restored.DisconnectedIconColorArgb);
        Assert.True(restored.UseModernVisualStyles);
        Assert.True(restored.ShowSessionTabs);
        restored.UpdateOptions(ServerSortOrder.Status, connectedColor, disconnectedColor, true, showSessionTabs: false);
        Assert.False(storage.LoadApplication(path).Settings.ShowSessionTabs);

        const string future = "{\"version\":3,\"kind\":\"application\"}";
        File.WriteAllText(path, future);
        Assert.Throws<UnsupportedFileVersionException>(() => session.UpdateOptions(ServerSortOrder.Name, null, null, false));
        Assert.Equal(ServerSortOrder.Status, session.ServerSortOrder);
        Assert.Equal(connectedColor, session.ConnectedIconColorArgb);
        Assert.Equal(disconnectedColor, session.DisconnectedIconColorArgb);
        Assert.True(session.UseModernVisualStyles);
        Assert.True(session.ShowSessionTabs);
        Assert.Equal(future, File.ReadAllText(path));
    }

    [Fact]
    public void ResettingEachTreeIconColorPersistsWithoutChangingTheOther()
    {
        string path = PathFor("reset-options.json");
        const int connectedColor = unchecked((int)0xFF2468AC);
        const int disconnectedColor = unchecked((int)0xFF8B5E3C);
        using SecretStore secrets = NewStore();
        WorkspaceSession session = WorkspaceSession.Load(path, storage, secrets);
        session.UpdateOptions(ServerSortOrder.Status, connectedColor, disconnectedColor, true);

        session.UpdateOptions(ServerSortOrder.Status, null, disconnectedColor, true);
        GlobalData firstReset = storage.LoadApplication(path).Settings;
        Assert.Null(firstReset.ConnectedIconColorArgb);
        Assert.Equal(disconnectedColor, firstReset.DisconnectedIconColorArgb);
        Assert.Equal(ServerSortOrder.Status, firstReset.ServerSortOrder);
        Assert.True(firstReset.UseModernVisualStyles);

        session.UpdateOptions(ServerSortOrder.Status, connectedColor, null, false);
        GlobalData secondReset = storage.LoadApplication(path).Settings;
        Assert.Equal(connectedColor, secondReset.ConnectedIconColorArgb);
        Assert.Null(secondReset.DisconnectedIconColorArgb);
        Assert.Equal(ServerSortOrder.Status, secondReset.ServerSortOrder);
        Assert.False(secondReset.UseModernVisualStyles);
    }

    [Fact]
    public void GlobalCredentialUpdateIsPersistentAndFailedSaveLeavesStateUnchanged()
    {
        string path = PathFor("global-credentials.json");
        using SecretStore secrets = NewStore();
        WorkspaceSession session = WorkspaceSession.Load(path, storage, secrets);
        session.CaptureSession = () => new([], treeWidth: 250);
        SecretReference first = new(Guid.NewGuid());
        session.UpdateGlobalSettings(new(credentials: new(null, first)), [new(first, SecretKind.UsernamePassword, "Global")]);
        Assert.Equal(first, storage.LoadApplication(path).Settings.Defaults.Credentials!.DirectSecret);
        Assert.Null(Assert.Single(storage.LoadApplication(path).Settings.Secrets).GetCiphertext());
        Assert.Equal(250, storage.LoadApplication(path).Session.TreeWidth);
        session.CaptureSession = () => new([], treeWidth: 400);
        const string future = "{\"version\":3,\"kind\":\"application\"}";
        File.WriteAllText(path, future);
        SecretReference second = new(Guid.NewGuid());
        Assert.Throws<UnsupportedFileVersionException>(() => session.UpdateGlobalSettings(
            new(credentials: new(null, second)), [new(second, SecretKind.UsernamePassword, "Replacement")]));
        Assert.Equal(future, File.ReadAllText(path));
        Assert.Equal(first, session.Workspace.GlobalDefaults.Credentials!.DirectSecret);
        Assert.Equal(first, Assert.Single(secrets.Snapshot()).Reference);
        Assert.Equal(250, session.Session.TreeWidth);
    }

    [Fact]
    public void RestoreRetainsUnavailablePathsAndRegistersOnlyLoadedSecrets()
    {
        string path = PathFor("file.json");
        string missing = PathFor("missing.json");
        string future = PathFor("future.json");
        string globalPath = PathFor("global.json");
        ConnectionDocument document = new(Guid.NewGuid(), "File", []);
        ProtectedSecret local = new(new(Guid.NewGuid(), document.Id), SecretKind.GatewayToken, "Local", "provider", [1, 2]);
        ProtectedSecret shared = new(new(Guid.NewGuid()), SecretKind.UsernamePassword, "Global", "provider", [3, 4]);
        storage.SaveConnection(path, new(document, [local]));
        File.WriteAllText(future, "{\"version\":3,\"kind\":\"connections\"}");
        storage.SaveApplication(globalPath, new(new(SettingsOverrides.Empty, [], [shared]), new([], openFiles: [path, missing, future])));
        using SecretStore secrets = NewStore();
        WorkspaceSession session = WorkspaceSession.Load(globalPath, storage, secrets);

        Assert.Equal(path, Assert.Single(session.Files).Path);
        Assert.Equal(2, session.Failures.Count);
        Assert.Contains(secrets.Snapshot(), item => item.Reference == local.Reference && item.GetCiphertext()!.SequenceEqual(new byte[] { 1, 2 }));
        Assert.Contains(secrets.Snapshot(), item => item.Reference == shared.Reference);
        session.SaveApplication();
        Assert.Equal([path, missing, future], storage.LoadApplication(globalPath).Session.OpenFiles);
        Assert.Equal(shared.Reference, Assert.Single(storage.LoadApplication(globalPath).Settings.Secrets).Reference);
        session.Close(document.Id);
        Assert.Equal(shared.Reference, Assert.Single(secrets.Snapshot()).Reference);
        session.SaveApplication();
        Assert.Equal([missing, future], storage.LoadApplication(globalPath).Session.OpenFiles);
        session.ForgetUnavailable(missing);
        session.SaveApplication();
        Assert.Equal(future, Assert.Single(storage.LoadApplication(globalPath).Session.OpenFiles));
    }

    [Fact]
    public void OpenSaveAsAndClosePreserveDataAndRejectConflictingPathsAndIds()
    {
        string first = PathFor("first.json");
        string second = PathFor("second.json");
        string copy = PathFor("copy.json");
        string globalPath = PathFor("global.json");
        ConnectionDocument document = new(Guid.NewGuid(), "File", []);
        ProtectedSecret secret = new(new(Guid.NewGuid(), document.Id), SecretKind.GatewayCookie, "Cookie", "original-provider", [9, 8]);
        storage.SaveConnection(first, new(document, [secret]));
        storage.SaveConnection(second, new(document, [secret]));
        using SecretStore secrets = NewStore();
        WorkspaceSession session = WorkspaceSession.Load(globalPath, storage, secrets);
        session.Open(first);
        Assert.Throws<InvalidOperationException>(() => session.Open(first));
        Assert.Throws<InvalidOperationException>(() => session.Open(second));
        Assert.Throws<InvalidOperationException>(() => session.SaveAs(document.Id, globalPath));
        Assert.Throws<IOException>(() => session.Create(first));
        session.SaveAs(document.Id, copy);
        Assert.Equal(copy, Assert.Single(session.Files).Path);
        ProtectedSecret saved = Assert.Single(storage.LoadConnection(copy).Secrets);
        Assert.Equal("original-provider", saved.ProviderId);
        Assert.Equal(new byte[] { 9, 8 }, saved.GetCiphertext());
        session.SaveApplication();
        Assert.Equal(copy, Assert.Single(storage.LoadApplication(globalPath).Session.OpenFiles));
        session.Close(document.Id);
        Assert.Empty(secrets.Snapshot());
    }

    [Fact]
    public void SaveAsRejectsNewerFileWithoutChangingTheOpenPath()
    {
        string first = PathFor("first.json");
        string future = PathFor("future.json");
        string globalPath = PathFor("global.json");
        const string futureContents = "{\"version\":3,\"kind\":\"connections\"}";
        ConnectionDocument document = new(Guid.NewGuid(), "File", []);
        storage.SaveConnection(first, new(document, []));
        File.WriteAllText(future, futureContents);
        using SecretStore secrets = NewStore();
        WorkspaceSession session = WorkspaceSession.Load(globalPath, storage, secrets);
        session.Open(first);

        Assert.Throws<UnsupportedFileVersionException>(() => session.SaveAs(document.Id, future));
        Assert.Equal(futureContents, File.ReadAllText(future));
        Assert.Equal(first, Assert.Single(session.Files).Path);
        session.SaveApplication();
        Assert.Equal(first, Assert.Single(storage.LoadApplication(globalPath).Session.OpenFiles));
    }

    [Fact]
    public void DuplicateRememberedPathCanBeForgottenWithoutClosingOpenFile()
    {
        string file = PathFor("file.json");
        string globalPath = PathFor("global.json");
        ConnectionDocument document = new(Guid.NewGuid(), "File", []);
        storage.SaveConnection(file, new(document, []));
        storage.SaveApplication(globalPath, new(new(SettingsOverrides.Empty, [], []), new([], openFiles: [file, file])));
        using SecretStore secrets = NewStore();
        WorkspaceSession session = WorkspaceSession.Load(globalPath, storage, secrets);
        Assert.Single(session.Files);
        Assert.Single(session.Failures);

        session.ForgetUnavailable(file);
        session.SaveApplication();
        Assert.Single(session.Files);
        Assert.Empty(session.Failures);
        Assert.Equal(file, Assert.Single(storage.LoadApplication(globalPath).Session.OpenFiles));
    }

    [Fact]
    public void PreviouslyUnavailableFileCanBeOpenedWithoutDuplicatingRememberedPath()
    {
        string file = PathFor("later.json");
        string globalPath = PathFor("global.json");
        storage.SaveApplication(globalPath, new(new(SettingsOverrides.Empty, [], []), new([], openFiles: [file])));
        using SecretStore secrets = NewStore();
        WorkspaceSession session = WorkspaceSession.Load(globalPath, storage, secrets);
        Assert.Single(session.Failures);
        ConnectionDocument document = new(Guid.NewGuid(), "Later", []);
        ProtectedSecret secret = new(new(Guid.NewGuid(), document.Id), SecretKind.GatewayToken, "Token");
        storage.SaveConnection(file, new(document, [secret]));

        session.Open(file);
        session.SaveApplication();
        Assert.Empty(session.Failures);
        Assert.Equal(document.Id, Assert.Single(session.Files).Document.Id);
        Assert.Equal(secret.Reference, Assert.Single(secrets.Snapshot()).Reference);
        Assert.Equal(file, Assert.Single(storage.LoadApplication(globalPath).Session.OpenFiles));
    }

    [Fact]
    public void ConflictingSecretsDoNotPartiallyRegisterAnOpenedFile()
    {
        string file = PathFor("conflict.json");
        ConnectionDocument document = new(Guid.NewGuid(), "File", []);
        ProtectedSecret first = new(new(Guid.NewGuid(), document.Id), SecretKind.GatewayToken, "First");
        ProtectedSecret conflict = new(new(Guid.NewGuid(), document.Id), SecretKind.GatewayToken, "Conflict");
        storage.SaveConnection(file, new(document, [first, conflict]));
        using SecretStore secrets = NewStore();
        WorkspaceSession session = WorkspaceSession.Load(PathFor("global.json"), storage, secrets);
        secrets.Add(conflict);

        Assert.Throws<InvalidOperationException>(() => session.Open(file));
        Assert.Empty(session.Files);
        Assert.Equal(conflict.Reference, Assert.Single(secrets.Snapshot()).Reference);
    }

    [Fact]
    public void InvalidGlobalFileIsNotTreatedAsFirstRunOrOverwritten()
    {
        string path = PathFor("global.json");
        const string future = "{\"version\":3,\"kind\":\"global\"}";
        File.WriteAllText(path, future);
        using SecretStore secrets = NewStore();
        Assert.Throws<UnsupportedFileVersionException>(() => WorkspaceSession.Load(path, storage, secrets));
        Assert.Equal(future, File.ReadAllText(path));
    }

    [Theory]
    [InlineData("application.json")]
    [InlineData("missing\\application.json")]
    public void LoadingMissingApplicationUsesFirstRunDefaults(string relativePath)
    {
        string path = PathFor(relativePath);
        using SecretStore secrets = NewStore();
        WorkspaceSession restored = WorkspaceSession.Load(path, storage, secrets);

        Assert.False(restored.UseModernVisualStyles);
        Assert.Empty(restored.Files);
        Assert.Empty(restored.Failures);
        Assert.Empty(secrets.Snapshot());
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void TemporaryEntryUsesInheritedSettingsWithoutDirtyingOrSavingFile()
    {
        string path = PathFor("temporary.yacman");
        Guid fileId = Guid.NewGuid();
        Guid groupId = Guid.NewGuid();
        CredentialProfile profile = new(Guid.NewGuid(), "Group credentials");
        ConnectionGroup group = new(groupId, "Servers", [],
            new([new RdpConnectionSettings(3391)], new(new ProfileReference(profile.Id, fileId))));
        ConnectionDocument document = new(fileId, "File", [group], profiles: [profile]);
        storage.SaveConnection(path, new(document, []));
        using SecretStore secrets = NewStore();
        WorkspaceSession session = WorkspaceSession.Load(PathFor("global.json"), storage, secrets);
        session.Open(path);
        ConnectionEntry temporary = new(Guid.NewGuid(), "Temporary", ConnectionType.Rdp, "host");

        session.AddTemporaryEntry(fileId, groupId, temporary);

        ConnectionEntry resolvedEntry = session.Workspace.Files.Single().FindEntry(temporary.Id);
        Assert.Same(temporary, resolvedEntry);
        Assert.Equal(3391, session.Workspace.ResolveSection<RdpConnectionSettings>(fileId, temporary.Id)!.Value.Port);
        Assert.Equal(profile.Id, session.Workspace.ResolveProfile(fileId, temporary.Id)!.Id);
        Assert.Same(temporary, Assert.Single(session.TemporaryEntries(fileId, groupId)));
        Assert.False(session.IsDirty(fileId));
        session.Save(fileId);
        Assert.Empty(storage.LoadConnection(path).Document.FindGroup(groupId).Entries);
        Assert.True(session.RemoveTemporaryEntry(fileId, temporary.Id));
        Assert.False(session.RemoveTemporaryEntry(fileId, temporary.Id));
        Assert.Throws<KeyNotFoundException>(() => session.Workspace.Files.Single().FindEntry(temporary.Id));
    }

    [Fact]
    public void ProfileRepairSavesGlobalsAndKeepsFileChangesPendingWithoutPersistingTemporaryEntries()
    {
        string filePath = PathFor("repair.yacman");
        string globalPath = PathFor("repair-global.json");
        ProfileReference missing = new(Guid.NewGuid());
        ConnectionGroup group = new(Guid.NewGuid(), "Group", []);
        ConnectionDocument file = new(Guid.NewGuid(), "File", [group], new(credentials: new(missing)));
        storage.SaveConnection(filePath, new(file, []));
        using SecretStore secrets = NewStore();
        WorkspaceSession session = WorkspaceSession.Load(globalPath, storage, secrets);
        session.Open(filePath);
        session.UpdateGlobalSettings(new(credentials: new(missing)));
        SecretReference secret = new(Guid.NewGuid());
        CredentialProfile profile = new(Guid.NewGuid(), "Replacement", secret);
        session.SaveProfile(null, profile, new ProtectedSecret(secret, SecretKind.UsernamePassword, "Password"));
        ConnectionEntry temporary = new(Guid.NewGuid(), "Temporary", ConnectionType.Rdp, "host");
        session.AddTemporaryEntry(file.Id, group.Id, temporary);
        ProfileReference replacement = new(profile.Id);

        session.RepairMissingProfiles(session.Workspace.FindMissingProfiles(), MissingProfileRepairAction.Replace, replacement);

        Assert.Equal(replacement, storage.LoadApplication(globalPath).Settings.Defaults.Credentials!.Reference);
        Assert.True(session.IsDirty(file.Id));
        Assert.Equal(missing, storage.LoadConnection(filePath).Document.Overrides.Credentials!.Reference);
        Assert.Equal(replacement, session.Workspace.ResolveCredentials(file.Id, temporary.Id)!.Value.Reference);
        session.Save(file.Id);
        ConnectionDocument saved = storage.LoadConnection(filePath).Document;
        Assert.Equal(replacement, saved.Overrides.Credentials!.Reference);
        Assert.Empty(saved.FindGroup(group.Id).Entries);
        Assert.Empty(session.Workspace.FindMissingProfiles());
    }
}
