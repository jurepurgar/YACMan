using YACMan.Core.ConnectionSettings.Mcp;
using YACMan.Core.ConnectionSettings.Rdp;
using YACMan.Core.Secrets;

namespace YACMan.Core.ConnectionTree;

public enum SettingsSourceKind { ProtocolDefault, Global, File, Node }

public sealed record SettingsSource(SettingsSourceKind Kind, Guid? FileId = null, Guid? NodeId = null);
public sealed record ResolvedSetting<T>(T Value, SettingsSource Source);
public sealed record ProfileReferenceIssue(ProfileReference Reference, SettingsSource Source, Type? SectionType = null);
public sealed record ProfileReferenceUsage(SettingsSource Source, Type? SectionType);

public sealed class ConnectionWorkspace
{
    private readonly Dictionary<Guid, ConnectionDocument> filesById = [];

    public ConnectionWorkspace(IEnumerable<ConnectionDocument> files, SettingsOverrides? globalDefaults = null,
        IEnumerable<CredentialProfile>? globalProfiles = null)
    {
        ArgumentNullException.ThrowIfNull(files);
        ConnectionDocument[] copy = [.. files];
        foreach (ConnectionDocument file in copy)
        {
            if (file is null || !filesById.TryAdd(file.Id, file))
            {
                throw new ArgumentException("Files cannot be null or have duplicate IDs.", nameof(files));
            }
        }
        GlobalDefaults = globalDefaults ?? SettingsOverrides.Empty;
        if (GlobalDefaults.GetSection<McpAccessSettings>() is not null)
        {
            throw new ArgumentException("MCP visibility and tool access are configured on files, groups and servers, not global defaults.", nameof(globalDefaults));
        }
        if (GlobalDefaults.Credentials?.DirectSecret is { FileId: not null } ||
            GlobalDefaults.GetSection<RdpGatewaySettings>()?.DirectSecret is { FileId: not null })
        {
            throw new ArgumentException("Global credentials must use a global secret.", nameof(globalDefaults));
        }

        if (GetProfileReferences(GlobalDefaults).Any(reference => reference.FileId is not null))
        {
            throw new ArgumentException("Global defaults can only reference a global profile.", nameof(globalDefaults));
        }
        Files = Array.AsReadOnly(copy);
        GlobalProfiles = CredentialProfile.CopyAndValidate(globalProfiles);
    }

    public IReadOnlyList<ConnectionDocument> Files { get; }
    public SettingsOverrides GlobalDefaults { get; }
    public IReadOnlyList<CredentialProfile> GlobalProfiles { get; }

    public ProviderConfiguration? GetSecretProtectionConfiguration(ProtectedSecret secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        if (secret.ProviderId is not { } providerId)
        {
            return null;
        }
        if (secret.Reference.FileId is { } fileId)
        {
            if (!filesById.TryGetValue(fileId, out ConnectionDocument? file))
            {
                throw new InvalidOperationException("The secret's connection file is not open.");
            }
            ProviderConfiguration? local = file.Overrides.GetSection<SecretProtectionSettings>()?.GetConfiguration(providerId);
            if (local is not null)
            {
                return local;
            }
        }
        return GlobalDefaults.GetSection<SecretProtectionSettings>()?.GetConfiguration(providerId);
    }

    public ResolvedSetting<TSection>? ResolveSection<TSection>(Guid fileId, Guid? nodeId)
        where TSection : SettingsSection
    {
        foreach (var (Overrides, Source) in GetLevels(fileId, nodeId))
        {
            if (Overrides.GetSection<TSection>() is { } value)
            {
                return new(value, Source);
            }
        }
        return null;
    }

    public ResolvedSetting<TSection> ResolveSection<TSection>(Guid fileId, Guid? nodeId, TSection protocolDefault)
        where TSection : SettingsSection
    {
        ArgumentNullException.ThrowIfNull(protocolDefault);
        return ResolveSection<TSection>(fileId, nodeId)
            ?? new(protocolDefault, new(SettingsSourceKind.ProtocolDefault));
    }

    public ResolvedSetting<ProfileSelection>? ResolveCredentials(Guid fileId, Guid? nodeId)
    {
        foreach (var (Overrides, Source) in GetLevels(fileId, nodeId))
        {
            if (Overrides.Credentials is { } value)
            {
                return new(value, Source);
            }
        }
        return null;
    }

    public CredentialProfile? ResolveProfile(Guid fileId, Guid? nodeId)
    {
        ProfileSelection? selection = ResolveCredentials(fileId, nodeId)?.Value;
        if (selection?.DirectSecret is not null || selection?.Laps is not null)
        {
            throw new InvalidOperationException("The selected credentials are direct settings, not a profile.");
        }

        ProfileReference? reference = selection?.Reference;
        if (reference is null)
        {
            return null;
        }
        return ResolveProfileReference(fileId, reference);
    }

    public CredentialProfile ResolveProfileReference(Guid fileId, ProfileReference reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        if (!ProfileExists(reference, fileId))
        {
            throw new InvalidOperationException($"Profile {reference.ProfileId} is missing or unavailable to file {fileId}.");
        }
        IReadOnlyList<CredentialProfile> profiles = reference.FileId is null
            ? GlobalProfiles : filesById[reference.FileId.Value].Profiles;
        return profiles.First(profile => profile.Id == reference.ProfileId);
    }

    public IReadOnlyList<ProfileReferenceIssue> FindMissingProfiles()
    {
        List<ProfileReferenceIssue> issues = [];
        foreach (var (Overrides, Source) in AllLevels())
        {
            foreach (var (reference, sectionType) in GetProfileReferenceDetails(Overrides).Distinct())
            {
                if (!ProfileExists(reference, Source.FileId))
                {
                    issues.Add(new(reference, Source, sectionType));
                }
            }
        }
        return issues.AsReadOnly();
    }

    public IReadOnlyList<ProfileReferenceUsage> FindProfileReferences(ProfileReference reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        List<ProfileReferenceUsage> usages = [];
        foreach (var (overrides, source) in AllLevels())
        {
            foreach (var (found, sectionType) in GetProfileReferenceDetails(overrides).Distinct())
            {
                if (found == reference)
                {
                    usages.Add(new(source, sectionType));
                }
            }
        }
        return usages.AsReadOnly();
    }

    public ConnectionWorkspace DeleteProfile(ProfileReference reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        if (!ProfileExists(reference, reference.FileId))
        {
            throw new KeyNotFoundException("The profile does not exist in this workspace.");
        }
        if (FindProfileReferences(reference).Count != 0)
        {
            throw new InvalidOperationException("The profile is referenced by global settings or an open file.");
        }
        if (reference.FileId is null)
        {
            return new ConnectionWorkspace(Files, GlobalDefaults, GlobalProfiles.Where(p => p.Id != reference.ProfileId));
        }
        ConnectionDocument file = filesById[reference.FileId.Value];
        ConnectionDocument updated = new(file.Id, file.Name, file.Groups, file.Overrides,
            file.Profiles.Where(p => p.Id != reference.ProfileId));
        return new ConnectionWorkspace(Files.Select(f => f.Id == file.Id ? updated : f), GlobalDefaults, GlobalProfiles);
    }

    private bool ProfileExists(ProfileReference reference, Guid? contextFileId)
    {
        if (reference.FileId is null)
        {
            return GlobalProfiles.Any(profile => profile.Id == reference.ProfileId);
        }
        return reference.FileId == contextFileId && filesById.TryGetValue(reference.FileId.Value, out ConnectionDocument? file)
            && file.Profiles.Any(profile => profile.Id == reference.ProfileId);
    }

    private IEnumerable<(SettingsOverrides Overrides, SettingsSource Source)> GetLevels(Guid fileId, Guid? nodeId)
    {
        if (!filesById.TryGetValue(fileId, out ConnectionDocument? file))
        {
            throw new KeyNotFoundException($"File ID {fileId} is not open.");
        }
        if (nodeId is { } id)
        {
            ConnectionGroup group;
            if (file.EntriesById.TryGetValue(id, out var item))
            {
                yield return (item.Entry.Overrides, new(SettingsSourceKind.Node, fileId, id));
                group = item.Group;
            }
            else if (!file.GroupsById.TryGetValue(id, out group!))
            {
                throw new KeyNotFoundException($"Group or entry ID {id} is not in this file.");
            }
            while (true)
            {
                yield return (group.Overrides, new(SettingsSourceKind.Node, fileId, group.Id));
                if (file.GetParentGroupId(group.Id) is not { } parentId)
                {
                    break;
                }

                group = file.FindGroup(parentId);
            }
        }
        yield return (file.Overrides, new(SettingsSourceKind.File, fileId));
        yield return (GlobalDefaults, new(SettingsSourceKind.Global));
    }

    private IEnumerable<(SettingsOverrides Overrides, SettingsSource Source)> AllLevels()
    {
        yield return (GlobalDefaults, new(SettingsSourceKind.Global));
        foreach (ConnectionDocument file in Files)
        {
            yield return (file.Overrides, new(SettingsSourceKind.File, file.Id));
            foreach (ConnectionGroup group in file.GroupsById.Values)
            {
                yield return (group.Overrides, new(SettingsSourceKind.Node, file.Id, group.Id));
                foreach (ConnectionEntry entry in group.Entries)
                {
                    yield return (entry.Overrides, new(SettingsSourceKind.Node, file.Id, entry.Id));
                }
            }
        }
    }

    private static IEnumerable<ProfileReference> GetProfileReferences(SettingsOverrides overrides) =>
        GetProfileReferenceDetails(overrides).Select(item => item.Reference);

    private static IEnumerable<(ProfileReference Reference, Type? SectionType)> GetProfileReferenceDetails(SettingsOverrides overrides)
    {
        if (overrides.Credentials?.Reference is { } reference)
        {
            yield return (reference, null);
        }
        foreach (SettingsSection section in overrides.Sections)
        {
            foreach (ProfileReference sectionReference in section.ProfileReferences)
            {
                yield return (sectionReference, section.GetType());
            }
        }
    }
}
