using System.Security;
using System.Text.Json;
using YACMan.Core.ConnectionSettings.Rdp;
using YACMan.Core.ConnectionSettings.Ssh;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;

namespace YACMan.Core.Storage;

public sealed class WorkspaceSession
{
    private readonly JsonFileStorage storage;
    private readonly SecretStore secrets;
    private readonly string globalPath;
    private readonly List<RestoredConnectionFile> files = [];
    private readonly List<string> rememberedPaths = [];
    private readonly List<FileRestoreFailure> failures = [];
    private readonly HashSet<Guid> dirtyFiles = [];
    private readonly Dictionary<Guid, HashSet<SecretReference>> directSecrets = [];
    private readonly Dictionary<Guid, (Guid FileId, Guid GroupId, ConnectionEntry Entry)> temporaryEntries = [];
    private GlobalData global;
    private SessionData sessionData;

    private WorkspaceSession(string globalPath, JsonFileStorage storage, SecretStore secrets, ApplicationData application)
    {
        this.globalPath = Path.GetFullPath(globalPath);
        this.storage = storage;
        this.secrets = secrets;
        global = application.Settings;
        sessionData = application.Session;
        rememberedPaths.AddRange(sessionData.OpenFiles);
    }

    public IReadOnlyList<RestoredConnectionFile> Files => files.AsReadOnly();
    public IReadOnlyList<FileRestoreFailure> Failures => failures.AsReadOnly();

    public ConnectionWorkspace Workspace
    {
        get
        {
            ConnectionDocument[] documents = [.. files.Select(file =>
            {
                ConnectionDocument document = file.Document;
                foreach (var (FileId, GroupId, Entry) in temporaryEntries.Values.Where(item => item.FileId == document.Id))
                {
                    document = ConnectionDocumentEditor.AddEntry(document, GroupId, Entry);
                }
                return document;
            })];
            return new(documents, global.Defaults, global.Profiles);
        }
    }
    public SessionData Session => sessionData;
    public ServerSortOrder ServerSortOrder => global.ServerSortOrder;
    public int? ConnectedIconColorArgb => global.ConnectedIconColorArgb;
    public int? DisconnectedIconColorArgb => global.DisconnectedIconColorArgb;
    public bool UseModernVisualStyles => global.UseModernVisualStyles;
    public bool ShowSessionTabs => global.ShowSessionTabs;
    public bool McpEnabled => global.McpEnabled;
    public int McpPort => global.McpPort;
    public McpApprovalMode McpApprovalMode => global.McpApprovalMode;
    public IReadOnlyList<string> McpAllowedTools => global.McpAllowedTools;
    public bool SuppressWhatsNew => global.SuppressWhatsNew;
    public string? LastWhatsNewVersion => global.LastWhatsNewVersion;
    public bool HadApplicationStateAtStartup { get; private set; }
    public Func<SessionData>? CaptureSession { get; set; }

    public bool IsDirty(Guid fileId)
    {
        _ = Find(fileId);
        return dirtyFiles.Contains(fileId);
    }

    public void UpdateDocument(ConnectionDocument document, IEnumerable<ProtectedSecret>? newSecrets = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ProtectedSecret[] additions = newSecrets is null ? [] : [.. newSecrets];
        RestoredConnectionFile current = Find(document.Id);
        foreach (var (FileId, GroupId, Entry) in temporaryEntries.Values.Where(item => item.FileId == document.Id))
        {
            if (!document.GroupsById.TryGetValue(GroupId, out ConnectionGroup? group) || group.Groups.Count != 0)
            {
                throw new InvalidOperationException("A group containing a temporary server cannot be removed or changed to contain subgroups.");
            }
        }
        if (ReferenceEquals(current.Document, document))
        {
            if (additions.Length != 0)
            {
                throw new ArgumentException("New secrets require a document change.", nameof(newSecrets));
            }

            return;
        }
        HashSet<SecretReference> updatedReferences = [.. DirectReferences(document)];
        updatedReferences.UnionWith(document.Profiles.Select(profile => profile.Secret).OfType<SecretReference>());
        foreach (ProtectedSecret secret in additions)
        {
            ArgumentNullException.ThrowIfNull(secret);
            bool tokenCredential = secret.Kind == SecretKind.GatewayToken && (document.Profiles.Any(profile =>
                profile.Secret == secret.Reference && profile.Laps is null) || GatewayTokenReferences(document).Contains(secret.Reference));
            bool wrongDirectKind = AllOverrides(document).Any(overrides =>
                (overrides.Credentials is { DirectSecret: { } credential } selection && credential == secret.Reference &&
                    secret.Kind != SecretKind.UsernamePassword &&
                    (secret.Kind != SecretKind.SshKeyFile || selection.Laps is not null)) ||
                (overrides.GetSection<RdpGatewaySettings>() is { DirectSecret: { } direct } gateway && direct == secret.Reference &&
                    secret.Kind != (gateway.Credentials == RdpGatewayCredentials.DirectToken ? SecretKind.GatewayToken : SecretKind.UsernamePassword))) ||
                document.Profiles.Any(profile => profile.Secret == secret.Reference && profile.Laps is not null && secret.Kind != SecretKind.UsernamePassword);
            if (secret.Reference.FileId != document.Id || wrongDirectKind ||
                (secret.Kind != SecretKind.UsernamePassword && secret.Kind != SecretKind.SshKeyFile && !tokenCredential) || !updatedReferences.Contains(secret.Reference))
            {
                throw new ArgumentException("Each new secret must be a credential in this file.", nameof(newSecrets));
            }
        }

        HashSet<SecretReference> affected = directSecrets.TryGetValue(document.Id, out var existing)
            ? new(existing) : [];
        affected.UnionWith(DirectReferences(current.Document));
        affected.UnionWith(current.Document.Profiles.Select(profile => profile.Secret).OfType<SecretReference>());
        affected.UnionWith(updatedReferences);
        Dictionary<string, ProviderConfiguration> previous = EffectiveConfigurations(global.Defaults, current.Document.Overrides);
        Dictionary<string, ProviderConfiguration?> changed = ChangedConfigurations(previous,
            EffectiveConfigurations(global.Defaults, document.Overrides));
        HashSet<SecretReference> retained = [.. updatedReferences];
        retained.UnionWith(global.Profiles.Select(profile => profile.Secret).OfType<SecretReference>());
        IReadOnlyList<(ProtectedSecret Original, ProtectedSecret Replacement)> replacements =
            secrets.PrepareReprotection(FileSecrets(document.Id).Where(secret => !affected.Contains(secret.Reference) || retained.Contains(secret.Reference)), changed, previous);
        secrets.AddRange(additions);
        secrets.ReplaceRange(replacements);

        files[files.IndexOf(current)] = new(current.Path, document, current.HostKeys);
        directSecrets[document.Id] = affected;
        dirtyFiles.Add(document.Id);
    }

    public void AddTemporaryEntry(Guid fileId, Guid groupId, ConnectionEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        RestoredConnectionFile file = Find(fileId);
        if (file.Document.FindGroup(groupId).Groups.Count != 0)
        {
            throw new InvalidOperationException("Temporary servers can only be added to a group without subgroups.");
        }
        if (temporaryEntries.ContainsKey(entry.Id) || files.Any(item => item.Document.Id == entry.Id ||
            item.Document.GroupsById.ContainsKey(entry.Id) || item.Document.EntriesById.ContainsKey(entry.Id)))
        {
            throw new ArgumentException("The temporary entry ID is already in use.", nameof(entry));
        }
        _ = ConnectionDocumentEditor.AddEntry(file.Document, groupId, entry);
        temporaryEntries.Add(entry.Id, (fileId, groupId, entry));
    }

    public IReadOnlyList<ConnectionEntry> TemporaryEntries(Guid fileId, Guid groupId) => [.. temporaryEntries.Values
        .Where(item => item.FileId == fileId && item.GroupId == groupId)
        .Select(item => item.Entry)];

    public bool RemoveTemporaryEntry(Guid fileId, Guid entryId)
    {
        return temporaryEntries.TryGetValue(entryId, out var item) && item.FileId == fileId && temporaryEntries.Remove(entryId);
    }

    public void MoveEntry(Guid sourceFileId, Guid sourceGroupId, Guid entryId, Guid destinationFileId, Guid destinationGroupId)
    {
        RestoredConnectionFile source = Find(sourceFileId);
        RestoredConnectionFile destination = Find(destinationFileId);
        ConnectionGroup sourceGroup = source.Document.FindGroup(sourceGroupId);
        ConnectionEntry entry = sourceGroup.Entries.FirstOrDefault(item => item.Id == entryId)
            ?? throw new InvalidOperationException("The server is no longer in the source group.");
        ConnectionGroup destinationGroup = destination.Document.FindGroup(destinationGroupId);
        if (destinationGroup.Groups.Count != 0)
        {
            throw new InvalidOperationException("Servers cannot be moved into a group containing subgroups.");
        }
        if (sourceFileId == destinationFileId && sourceGroupId == destinationGroupId)
        {
            return;
        }

        ConnectionDocument removed = ConnectionDocumentEditor.DeleteEntry(source.Document, sourceGroupId, entryId);
        if (sourceFileId == destinationFileId)
        {
            UpdateDocument(ConnectionDocumentEditor.AddEntry(removed, destinationGroupId, entry));
            return;
        }

        SettingsOverrides overrides = entry.Overrides;
        if (DirectReferences(overrides).Any(reference => reference.FileId is not null) ||
            overrides.Credentials?.Reference?.FileId is not null ||
            overrides.Sections.SelectMany(section => section.ProfileReferences).Any(reference => reference.FileId is not null))
        {
            throw new InvalidOperationException("This server uses file-scoped credentials or profiles. Change them to inherited or global credentials before moving it to another file.");
        }

        ConnectionDocument target = ConnectionDocumentEditor.AddEntry(destination.Document, destinationGroupId, entry);
        UpdateDocument(target);
        UpdateDocument(removed);
    }

    public static WorkspaceSession Load(string globalPath, JsonFileStorage storage, SecretStore secrets)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(globalPath);
        ArgumentNullException.ThrowIfNull(storage);
        ArgumentNullException.ThrowIfNull(secrets);
        WorkspaceRestoreResult restored;
        try
        {
            restored = new WorkspaceRestore(storage).Restore(globalPath);
        }
        catch (FileNotFoundException)
        {
            return new(globalPath, storage, secrets, new ApplicationData(new(SettingsOverrides.Empty, [], []), new([])));
        }
        catch (DirectoryNotFoundException)
        {
            return new(globalPath, storage, secrets, new ApplicationData(new(SettingsOverrides.Empty, [], []), new([])));
        }

        WorkspaceSession session = new(globalPath, storage, secrets, restored.Application) { HadApplicationStateAtStartup = true };
        RegisterSecrets(secrets, restored.Secrets);
        session.files.AddRange(restored.Files);
        session.failures.AddRange(restored.Failures);
        return session;
    }

    public void Open(string path)
    {
        string fullPath = Normalize(path);
        EnsureNotGlobal(fullPath);
        if (files.Any(file => SamePath(file.Path, fullPath)))
        {
            throw new InvalidOperationException("This file is already open.");
        }

        ConnectionFileData data = storage.LoadConnection(fullPath);
        if (files.Any(file => file.Document.Id == data.Document.Id))
        {
            throw new InvalidOperationException("A connection file with the same ID is already open.");
        }

        RegisterSecrets(secrets, data.Secrets);
        RestoredConnectionFile opened = new(fullPath, data.Document, data.HostKeys);
        files.Add(opened);
        if (!rememberedPaths.Any(saved => SamePath(saved, fullPath)))
        {
            rememberedPaths.Add(fullPath);
        }

        failures.RemoveAll(failure => SamePath(failure.Path, fullPath));
    }

    public void Create(string path)
    {
        string fullPath = Normalize(path);
        EnsureNotGlobal(fullPath);
        if (File.Exists(fullPath))
        {
            throw new IOException("The selected file already exists. Open it instead.");
        }

        if (rememberedPaths.Any(saved => SamePath(saved, fullPath)))
        {
            throw new InvalidOperationException("The selected path is already remembered. Open it or choose another path.");
        }

        ConnectionDocument document = new(Guid.NewGuid(), Path.GetFileNameWithoutExtension(fullPath), []);
        storage.CreateConnection(fullPath, new(document, []));
        files.Add(new(fullPath, document));
        rememberedPaths.Add(fullPath);
    }

    public void ImportNew(string path, ConnectionFileData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        string fullPath = Normalize(path);
        EnsureNotGlobal(fullPath);
        if (rememberedPaths.Any(saved => SamePath(saved, fullPath)))
        {
            throw new InvalidOperationException("The selected path is already remembered. Choose another path.");
        }
        if (files.Any(file => file.Document.Id == data.Document.Id))
        {
            throw new InvalidOperationException("A connection file with the same ID is already open.");
        }
        HashSet<SecretReference> registered = [.. secrets.Snapshot().Select(secret => secret.Reference)];
        if (data.Secrets.Any(secret => registered.Contains(secret.Reference)))
        {
            throw new InvalidOperationException("A secret reference is already registered.");
        }

        storage.CreateConnection(fullPath, data);
        RegisterSecrets(secrets, data.Secrets);
        files.Add(new(fullPath, data.Document, data.HostKeys));
        rememberedPaths.Add(fullPath);
    }

    public void Save(Guid fileId)
    {
        RestoredConnectionFile file = Find(fileId);
        ProtectedSecret[] removed = UnusedDirectSecrets(file.Document);
        storage.SaveConnection(file.Path, new(file.Document, FileSecrets(fileId).Except(removed), file.HostKeys));
        RemoveSavedSecrets(fileId, removed);
        dirtyFiles.Remove(fileId);
    }

    public void SaveAs(Guid fileId, string path)
    {
        RestoredConnectionFile file = Find(fileId);
        string fullPath = Normalize(path);
        EnsureNotGlobal(fullPath);
        if (SamePath(file.Path, fullPath))
        {
            Save(fileId);
            return;
        }
        if (files.Any(other => other.Document.Id != fileId && SamePath(other.Path, fullPath)))
        {
            throw new InvalidOperationException("Another open file already uses this path.");
        }

        if (failures.Any(failure => SamePath(failure.Path, fullPath)))
        {
            throw new InvalidOperationException("The selected path belongs to an unavailable remembered file.");
        }

        ProtectedSecret[] removed = UnusedDirectSecrets(file.Document);
        storage.SaveConnection(fullPath, new(file.Document, FileSecrets(fileId).Except(removed), file.HostKeys));
        RemoveSavedSecrets(fileId, removed);
        int index = files.IndexOf(file);
        files[index] = new(fullPath, file.Document, file.HostKeys);
        int rememberedIndex = rememberedPaths.FindIndex(saved => SamePath(saved, file.Path));
        rememberedPaths.RemoveAll(saved => SamePath(saved, file.Path));
        rememberedPaths.Insert(rememberedIndex, fullPath);
        failures.RemoveAll(failure => SamePath(failure.Path, file.Path));
        dirtyFiles.Remove(fileId);
    }

    public void Close(Guid fileId, bool discardChanges = false)
    {
        RestoredConnectionFile file = Find(fileId);
        if (dirtyFiles.Contains(fileId) && !discardChanges)
        {
            throw new InvalidOperationException("The file has unsaved changes.");
        }

        foreach (ProtectedSecret secret in FileSecrets(fileId))
        {
            secrets.Remove(secret.Reference);
        }
        foreach (Guid entryId in temporaryEntries.Where(item => item.Value.FileId == fileId).Select(item => item.Key).ToArray())
        {
            temporaryEntries.Remove(entryId);
        }

        files.Remove(file);
        dirtyFiles.Remove(fileId);
        directSecrets.Remove(fileId);
        rememberedPaths.RemoveAll(path => SamePath(path, file.Path));
        failures.RemoveAll(failure => SamePath(failure.Path, file.Path));
    }

    public void ForgetUnavailable(string path)
    {
        if (failures.RemoveAll(failure => SamePath(failure.Path, path)) == 0)
        {
            throw new InvalidOperationException("The file is not unavailable.");
        }

        int index = rememberedPaths.FindIndex(saved => SamePath(saved, path));
        rememberedPaths.RemoveAll(saved => SamePath(saved, path));
        if (index >= 0 && files.Any(file => SamePath(file.Path, path)))
        {
            rememberedPaths.Insert(index, path);
        }
    }

    public void RepairMissingProfiles(IEnumerable<ProfileReferenceIssue> issues, MissingProfileRepairAction action, ProfileReference? replacement = null)
    {
        ConnectionWorkspace current = new(files.Select(file => file.Document), global.Defaults, global.Profiles);
        ConnectionWorkspace updated = MissingProfileRepair.Apply(current, issues, action, replacement, secrets.Snapshot());
        if (!ReferenceEquals(current.GlobalDefaults, updated.GlobalDefaults))
        {
            UpdateGlobalSettings(updated.GlobalDefaults);
        }
        foreach (ConnectionDocument document in updated.Files)
        {
            if (!ReferenceEquals(current.Files.First(file => file.Id == document.Id), document))
            {
                UpdateDocument(document);
            }
        }
    }

    public void UpdateGlobalSettings(SettingsOverrides defaults, IEnumerable<ProtectedSecret>? newSecrets = null)
    {
        ArgumentNullException.ThrowIfNull(defaults);
        _ = new ConnectionWorkspace([], defaults, global.Profiles);
        ProtectedSecret[] additions = newSecrets is null ? [] : [.. newSecrets];
        HashSet<SecretReference> references = [.. DirectReferences(defaults)];
        foreach (ProtectedSecret secret in additions)
        {
            ArgumentNullException.ThrowIfNull(secret);
            RdpGatewaySettings? gateway = defaults.GetSection<RdpGatewaySettings>();
            bool validPassword = secret.Kind == SecretKind.UsernamePassword &&
                (defaults.Credentials?.DirectSecret == secret.Reference ||
                 (gateway?.Credentials == RdpGatewayCredentials.DirectPassword && gateway.DirectSecret == secret.Reference)) &&
                !(gateway?.Credentials == RdpGatewayCredentials.DirectToken && gateway.DirectSecret == secret.Reference);
            bool validToken = secret.Kind == SecretKind.GatewayToken && gateway?.Credentials == RdpGatewayCredentials.DirectToken &&
                gateway.DirectSecret == secret.Reference && defaults.Credentials?.DirectSecret != secret.Reference;
            bool validKey = secret.Kind == SecretKind.SshKeyFile && defaults.Credentials?.DirectSecret == secret.Reference &&
                defaults.Credentials.Laps is null && gateway?.DirectSecret != secret.Reference;
            if (secret.Reference.FileId is not null || (!validPassword && !validToken && !validKey))
            {
                throw new ArgumentException("Each new secret must match a global direct credential.", nameof(newSecrets));
            }
        }
        HashSet<SecretReference> retained = [.. references];
        retained.UnionWith(global.Profiles.Select(profile => profile.Secret).OfType<SecretReference>());
        retained.UnionWith(files.SelectMany(file => file.Document.Profiles.Select(profile => profile.Secret).OfType<SecretReference>()));
        HashSet<SecretReference> removed = [.. DirectReferences(global.Defaults).Where(reference => !retained.Contains(reference))];
        ProtectedSecret[] snapshot = [.. secrets.Snapshot().Where(secret => secret.Reference.FileId is null)];
        Dictionary<string, ProviderConfiguration> previousGlobal = EffectiveConfigurations(global.Defaults, null);
        Dictionary<string, ProviderConfiguration?> changed = ChangedConfigurations(previousGlobal, EffectiveConfigurations(defaults, null));
        IReadOnlyList<(ProtectedSecret Original, ProtectedSecret Replacement)> replacements =
            secrets.PrepareReprotection(snapshot.Where(secret => !removed.Contains(secret.Reference)), changed, previousGlobal);
        List<(Guid FileId, IReadOnlyList<(ProtectedSecret Original, ProtectedSecret Replacement)> Replacements)> pending = [];
        foreach (RestoredConnectionFile file in files)
        {
            Dictionary<string, ProviderConfiguration> previousFile = EffectiveConfigurations(global.Defaults, file.Document.Overrides);
            Dictionary<string, ProviderConfiguration?> fileChanges = ChangedConfigurations(previousFile, EffectiveConfigurations(defaults, file.Document.Overrides));
            ProtectedSecret[] unused = UnusedDirectSecrets(file.Document);
            IReadOnlyList<(ProtectedSecret Original, ProtectedSecret Replacement)> fileReplacements =
                secrets.PrepareReprotection(FileSecrets(file.Document.Id).Except(unused), fileChanges, previousFile);
            if (fileReplacements.Count > 0)
            {
                pending.Add((file.Document.Id, fileReplacements));
            }
        }
        Dictionary<SecretReference, ProtectedSecret> rotated = replacements.ToDictionary(item => item.Original.Reference, item => item.Replacement);
        ProtectedSecret[] next = [.. snapshot.Where(secret => !removed.Contains(secret.Reference))
            .Select(secret => rotated.GetValueOrDefault(secret.Reference, secret)), .. additions];
        GlobalData updated = new(defaults, global.Profiles, next, global.HostKeys, global.ServerSortOrder,
            global.ConnectedIconColorArgb, global.DisconnectedIconColorArgb, global.UseModernVisualStyles, global.ShowSessionTabs,
            global.McpEnabled, global.McpPort, global.McpApprovalMode, global.McpAllowedTools, global.SuppressWhatsNew, global.LastWhatsNewVersion);
        secrets.AddRange(additions);
        try
        {
            SaveApplication(updated);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or SecurityException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            foreach (ProtectedSecret secret in additions)
            {
                secrets.Remove(secret.Reference);
            }
            throw;
        }
        secrets.ReplaceRange([.. replacements, .. pending.SelectMany(item => item.Replacements)]);
        foreach (ProtectedSecret secret in snapshot.Where(secret => removed.Contains(secret.Reference)))
        {
            secrets.Remove(secret.Reference);
        }
        global = updated;
        foreach (var (fileId, _) in pending)
        {
            dirtyFiles.Add(fileId);
        }
    }

    public void UpdateOptions(ServerSortOrder sortOrder, int? connectedIconColorArgb, int? disconnectedIconColorArgb,
        bool useModernVisualStyles, bool? showSessionTabs = null, bool? suppressWhatsNew = null)
    {
        GlobalData updated = new(global.Defaults, global.Profiles,
            secrets.Snapshot().Where(secret => secret.Reference.FileId is null), global.HostKeys, sortOrder,
            connectedIconColorArgb, disconnectedIconColorArgb, useModernVisualStyles, showSessionTabs ?? global.ShowSessionTabs,
            global.McpEnabled, global.McpPort, global.McpApprovalMode, global.McpAllowedTools,
            suppressWhatsNew ?? global.SuppressWhatsNew, global.LastWhatsNewVersion);
        SaveApplication(updated);
        global = updated;
    }

    public void UpdateServerSortOrder(ServerSortOrder sortOrder) =>
        UpdateOptions(sortOrder, global.ConnectedIconColorArgb, global.DisconnectedIconColorArgb, global.UseModernVisualStyles);

    public void SaveProfile(Guid? fileId, CredentialProfile profile, ProtectedSecret? newSecret = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (profile.Secret is { } reference && reference.FileId != fileId)
        {
            throw new ArgumentException("The profile secret must belong to its own scope.", nameof(profile));
        }

        if (newSecret is not null && (newSecret.Reference != profile.Secret ||
            (newSecret.Kind != SecretKind.UsernamePassword &&
                (profile.Laps is not null || (newSecret.Kind != SecretKind.GatewayToken && newSecret.Kind != SecretKind.SshKeyFile)))))
        {
            throw new ArgumentException("The new secret must match the profile's credential type.", nameof(newSecret));
        }

        if (fileId is { } id)
        {
            ConnectionDocument current = Find(id).Document;
            CredentialProfile? existing = current.Profiles.FirstOrDefault(item => item.Id == profile.Id);
            if (newSecret is null && SameProfile(existing, profile))
            {
                return;
            }

            CredentialProfile[] profiles = ReplaceProfile(current.Profiles, profile);
            UpdateDocument(new(current.Id, current.Name, current.Groups, current.Overrides, profiles), newSecret is null ? null : [newSecret]);
            return;
        }
        CredentialProfile? previous = global.Profiles.FirstOrDefault(item => item.Id == profile.Id);
        if (newSecret is null && SameProfile(previous, profile))
        {
            return;
        }

        SaveGlobalProfiles(ReplaceProfile(global.Profiles, profile), previous?.Secret, newSecret);
    }

    public void DeleteProfile(ProfileReference reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ConnectionWorkspace updated = Workspace.DeleteProfile(reference);
        if (reference.FileId is { } id)
        {
            UpdateDocument(updated.Files.First(file => file.Id == id));
            return;
        }
        CredentialProfile previous = global.Profiles.First(profile => profile.Id == reference.ProfileId);
        SaveGlobalProfiles(updated.GlobalProfiles, previous.Secret, null);
    }

    private static bool SameProfile(CredentialProfile? first, CredentialProfile second) =>
        first is not null && first.Id == second.Id && first.Name == second.Name &&
        first.Secret == second.Secret && first.Laps == second.Laps;

    private static CredentialProfile[] ReplaceProfile(IReadOnlyList<CredentialProfile> profiles, CredentialProfile profile)
    {
        List<CredentialProfile> result = [.. profiles];
        int index = result.FindIndex(item => item.Id == profile.Id);
        if (index < 0)
        {
            result.Add(profile);
        }
        else
        {
            result[index] = profile;
        }

        return [.. result];
    }

    private void SaveGlobalProfiles(IReadOnlyList<CredentialProfile> profiles, SecretReference? previous, ProtectedSecret? newSecret)
    {
        ProtectedSecret[] snapshot = [.. secrets.Snapshot().Where(secret => secret.Reference.FileId is null)];
        if (newSecret is not null && (newSecret.Reference.FileId is not null || snapshot.Any(secret => secret.Reference == newSecret.Reference)))
        {
            throw new ArgumentException("The new global secret is already registered or has an invalid scope.", nameof(newSecret));
        }

        bool used = previous is not null && (DirectReferences(global.Defaults).Contains(previous) ||
            profiles.Any(profile => profile.Secret == previous) || files.Any(file => file.Document.Profiles.Any(profile => profile.Secret == previous)));
        bool removePrevious = previous is not null && !used;
        ProtectedSecret[] next = [.. snapshot.Where(secret => !removePrevious || secret.Reference != previous)];
        if (newSecret is not null)
        {
            next = [.. next, newSecret];
        }

        GlobalData updated = new(global.Defaults, profiles, next, global.HostKeys, global.ServerSortOrder,
            global.ConnectedIconColorArgb, global.DisconnectedIconColorArgb, global.UseModernVisualStyles, global.ShowSessionTabs,
            global.McpEnabled, global.McpPort, global.McpApprovalMode, global.McpAllowedTools, global.SuppressWhatsNew, global.LastWhatsNewVersion);
        SaveApplication(updated);
        if (newSecret is not null)
        {
            secrets.Add(newSecret);
        }

        if (removePrevious && snapshot.Any(secret => secret.Reference == previous))
        {
            secrets.Remove(previous!);
        }

        global = updated;
    }

    public void UpdateMcpSettings(bool enabled, int port, McpApprovalMode? approvalMode = null, IEnumerable<string>? allowedTools = null)
    {
        GlobalData updated = new(global.Defaults, global.Profiles,
            secrets.Snapshot().Where(secret => secret.Reference.FileId is null), global.HostKeys, global.ServerSortOrder,
            global.ConnectedIconColorArgb, global.DisconnectedIconColorArgb, global.UseModernVisualStyles, global.ShowSessionTabs,
            enabled, port, approvalMode ?? global.McpApprovalMode, allowedTools ?? global.McpAllowedTools,
            global.SuppressWhatsNew, global.LastWhatsNewVersion);
        SaveApplication(updated);
        global = updated;
    }

    public void UpdateWhatsNew(bool suppressWhatsNew, string version)
    {
        GlobalData updated = new(global.Defaults, global.Profiles,
            secrets.Snapshot().Where(secret => secret.Reference.FileId is null), global.HostKeys, global.ServerSortOrder,
            global.ConnectedIconColorArgb, global.DisconnectedIconColorArgb, global.UseModernVisualStyles, global.ShowSessionTabs,
            global.McpEnabled, global.McpPort, global.McpApprovalMode, global.McpAllowedTools, suppressWhatsNew, version);
        SaveApplication(updated);
        global = updated;
    }

    public void SaveApplication() => SaveApplication(new GlobalData(global.Defaults, global.Profiles,
        secrets.Snapshot().Where(secret => secret.Reference.FileId is null), global.HostKeys, global.ServerSortOrder,
        global.ConnectedIconColorArgb, global.DisconnectedIconColorArgb, global.UseModernVisualStyles, global.ShowSessionTabs,
        global.McpEnabled, global.McpPort, global.McpApprovalMode, global.McpAllowedTools, global.SuppressWhatsNew, global.LastWhatsNewVersion));

    public SshHostKeyDecision EvaluateHostKey(Guid fileId, SshHostKey presented) =>
        SshHostKeyPolicy.Evaluate(presented, Find(fileId).HostKeys, global.HostKeys);

    public void SaveHostKey(Guid fileId, SshHostKey key, SshHostKeyScope scope)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (!Enum.IsDefined(scope))
        {
            throw new ArgumentOutOfRangeException(nameof(scope));
        }
        RestoredConnectionFile file = Find(fileId);
        if (scope == SshHostKeyScope.ConnectionFile)
        {
            ConnectionFileData onDisk = storage.LoadConnection(file.Path);
            if (onDisk.Document.Id != fileId)
            {
                throw new InvalidOperationException("The connection file identity changed on disk.");
            }
            SshHostKeyDecision current = SshHostKeyPolicy.Evaluate(key, file.HostKeys, []);
            SshHostKeyDecision disk = SshHostKeyPolicy.Evaluate(key, onDisk.HostKeys, []);
            if (current.Status != disk.Status || (current.TrustedKey is not null &&
                (disk.TrustedKey is null || !current.TrustedKey.HasSameKey(disk.TrustedKey))))
            {
                throw new InvalidOperationException("The saved host key changed on disk. Reopen the connection file.");
            }
            SshHostKey[] keys = [.. onDisk.HostKeys.Where(item => !item.IsSameEndpoint(key)), key];
            storage.SaveConnection(file.Path, new(onDisk.Document, onDisk.Secrets, keys));
            files[files.IndexOf(file)] = new(file.Path, file.Document, Array.AsReadOnly(keys));
            return;
        }
        if (SshHostKeyPolicy.Evaluate(key, file.HostKeys, []).Status != SshHostKeyStatus.Unknown)
        {
            throw new InvalidOperationException("This host is already trusted in the connection file. Replace that key instead.");
        }
        IReadOnlyList<SshHostKey> existingGlobalKeys = global.HostKeys;
        if (File.Exists(globalPath))
        {
            GlobalData onDisk = storage.LoadApplication(globalPath).Settings;
            existingGlobalKeys = onDisk.HostKeys;
            SshHostKeyDecision current = SshHostKeyPolicy.Evaluate(key, [], global.HostKeys);
            SshHostKeyDecision disk = SshHostKeyPolicy.Evaluate(key, [], existingGlobalKeys);
            if (current.Status != disk.Status || (current.TrustedKey is not null &&
                (disk.TrustedKey is null || !current.TrustedKey.HasSameKey(disk.TrustedKey))))
            {
                throw new InvalidOperationException("The saved host key changed on disk. Restart YACMan before updating it.");
            }
        }
        else if (global.HostKeys.Count != 0)
        {
            throw new InvalidOperationException("The application storage is missing. Restart YACMan before updating host keys.");
        }
        SshHostKey[] globalKeys = [.. existingGlobalKeys.Where(item => !item.IsSameEndpoint(key)), key];
        GlobalData updated = new(global.Defaults, global.Profiles,
            secrets.Snapshot().Where(secret => secret.Reference.FileId is null), globalKeys, global.ServerSortOrder,
            global.ConnectedIconColorArgb, global.DisconnectedIconColorArgb, global.UseModernVisualStyles, global.ShowSessionTabs,
            global.McpEnabled, global.McpPort, global.McpApprovalMode, global.McpAllowedTools, global.SuppressWhatsNew, global.LastWhatsNewVersion);
        SaveApplication(updated);
        global = updated;
    }

    private void SaveApplication(GlobalData settings)
    {
        SessionData current = CaptureSession?.Invoke() ?? sessionData;
        SessionData next = new(current.Connections, current.MainWindow, current.TreeWidth, rememberedPaths);
        string directory = Path.GetDirectoryName(globalPath) ?? throw new InvalidOperationException("The application state path has no directory.");
        Directory.CreateDirectory(directory);
        storage.SaveApplication(globalPath, new(settings, next));
        sessionData = next;
    }

    private static Dictionary<string, ProviderConfiguration> EffectiveConfigurations(SettingsOverrides global, SettingsOverrides? file)
    {
        Dictionary<string, ProviderConfiguration> result = [with(StringComparer.Ordinal)];
        foreach ((string id, ProviderConfiguration value) in global.GetSection<SecretProtectionSettings>()?.Configurations ?? new Dictionary<string, ProviderConfiguration>())
        {
            result[id] = value;
        }
        if (file?.GetSection<SecretProtectionSettings>() is { } local)
        {
            foreach ((string id, ProviderConfiguration value) in local.Configurations)
            {
                result[id] = value;
            }
        }
        return result;
    }

    private static Dictionary<string, ProviderConfiguration?> ChangedConfigurations(IReadOnlyDictionary<string, ProviderConfiguration> oldValues, IReadOnlyDictionary<string, ProviderConfiguration> newValues)
    {
        Dictionary<string, ProviderConfiguration?> changed = [with(StringComparer.Ordinal)];
        foreach (string id in oldValues.Keys.Concat(newValues.Keys).Distinct(StringComparer.Ordinal))
        {
            ProviderConfiguration? before = oldValues.GetValueOrDefault(id);
            ProviderConfiguration? after = newValues.GetValueOrDefault(id);
            if (before is null ? after is not null : !before.HasSameValue(after))
            {
                changed[id] = after;
            }
        }
        return changed;
    }

    private RestoredConnectionFile Find(Guid fileId) => files.Find(file => file.Document.Id == fileId)
        ?? throw new KeyNotFoundException("The selected file is not open.");

    private IEnumerable<ProtectedSecret> FileSecrets(Guid fileId) => secrets.Snapshot().Where(secret => secret.Reference.FileId == fileId);

    private static IEnumerable<SettingsOverrides> AllOverrides(ConnectionDocument document) =>
        new[] { document.Overrides }.Concat(document.GroupsById.Values.Select(group => group.Overrides))
            .Concat(document.EntriesById.Values.Select(item => item.Entry.Overrides));

    private static IEnumerable<SecretReference> DirectReferences(SettingsOverrides overrides) =>
        new[] { overrides.Credentials?.DirectSecret, overrides.GetSection<RdpGatewaySettings>()?.DirectSecret }.OfType<SecretReference>();

    private static IEnumerable<SecretReference> DirectReferences(ConnectionDocument document) =>
        AllOverrides(document).SelectMany(DirectReferences);

    private static IEnumerable<SecretReference> GatewayTokenReferences(ConnectionDocument document) =>
        AllOverrides(document).Select(overrides => overrides.GetSection<RdpGatewaySettings>())
            .Where(gateway => gateway?.Credentials == RdpGatewayCredentials.DirectToken)
            .Select(gateway => gateway!.DirectSecret).OfType<SecretReference>();

    private ProtectedSecret[] UnusedDirectSecrets(ConnectionDocument document)
    {
        if (!directSecrets.TryGetValue(document.Id, out var affected))
        {
            return [];
        }

        HashSet<SecretReference> used = [.. DirectReferences(document)];
        used.UnionWith(document.Profiles.Concat(global.Profiles).Select(profile => profile.Secret).OfType<SecretReference>());
        return [.. FileSecrets(document.Id).Where(secret => affected.Contains(secret.Reference) && !used.Contains(secret.Reference))];
    }

    private void RemoveSavedSecrets(Guid fileId, IEnumerable<ProtectedSecret> removed)
    {
        foreach (ProtectedSecret secret in removed)
        {
            secrets.Remove(secret.Reference);
        }

        directSecrets.Remove(fileId);
    }

    private static void RegisterSecrets(SecretStore store, IReadOnlyList<ProtectedSecret> records)
    {
        HashSet<SecretReference> references = [.. store.Snapshot().Select(secret => secret.Reference)];
        foreach (ProtectedSecret record in records)
        {
            if (!references.Add(record.Reference))
            {
                throw new InvalidOperationException("A secret reference is already registered.");
            }
        }
        foreach (ProtectedSecret record in records)
        {
            store.Add(record);
        }
    }

    private void EnsureNotGlobal(string path)
    {
        if (SamePath(path, globalPath))
        {
            throw new InvalidOperationException("The application state file cannot be used as a connection file.");
        }
    }

    private static string Normalize(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Path.GetFullPath(path);
    }

    private static bool SamePath(string first, string second) =>
        string.Equals(Path.GetFullPath(first), Path.GetFullPath(second), StringComparison.OrdinalIgnoreCase);
}
