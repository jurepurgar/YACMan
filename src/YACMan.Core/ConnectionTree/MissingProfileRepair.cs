using YACMan.Core.ConnectionSettings.Rdp;
using YACMan.Core.Secrets;

namespace YACMan.Core.ConnectionTree;

public enum MissingProfileRepairAction { Replace, Inherit, NoCredentials, GatewayConnectionCredentials }

public static class MissingProfileRepair
{
    public static ConnectionWorkspace Apply(ConnectionWorkspace workspace, IEnumerable<ProfileReferenceIssue> issues,
        MissingProfileRepairAction action, ProfileReference? replacement, IEnumerable<ProtectedSecret> secrets)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(issues);
        ArgumentNullException.ThrowIfNull(secrets);
        ProfileReferenceIssue[] selected = [.. issues.Distinct()];
        if (selected.Length == 0 || !Enum.IsDefined(action) || (action == MissingProfileRepairAction.Replace) != (replacement is not null))
        {
            throw new ArgumentException("Select references and a valid repair action.");
        }
        HashSet<ProfileReferenceIssue> missing = [.. workspace.FindMissingProfiles()];
        ProtectedSecret[] snapshot = [.. secrets];
        foreach (ProfileReferenceIssue issue in selected)
        {
            if (!missing.Contains(issue))
            {
                throw new InvalidOperationException("A selected reference is no longer missing. Refresh the repair list.");
            }
            bool gateway = issue.SectionType == typeof(RdpGatewaySettings);
            if (issue.SectionType is not null && !gateway)
            {
                throw new InvalidOperationException("This settings section does not support profile repair.");
            }
            if ((gateway && action == MissingProfileRepairAction.NoCredentials) ||
                (!gateway && action == MissingProfileRepairAction.GatewayConnectionCredentials))
            {
                throw new InvalidOperationException("The selected repair action does not apply to all locations.");
            }
            if (replacement is not null)
            {
                CredentialProfile? profile = (replacement.FileId is null
                    ? workspace.GlobalProfiles.FirstOrDefault(item => item.Id == replacement.ProfileId)
                    : replacement.FileId == issue.Source.FileId
                        ? workspace.Files.FirstOrDefault(file => file.Id == replacement.FileId)?.Profiles.FirstOrDefault(item => item.Id == replacement.ProfileId)
                        : null) ?? throw new InvalidOperationException("The replacement profile is not available at every selected location.");
                CredentialProfileKind kind = CredentialProfileKindResolver.GetKind(profile, replacement.FileId, snapshot);
                if (gateway ? kind is not (CredentialProfileKind.UsernamePassword or CredentialProfileKind.GatewayToken)
                    : kind is not (CredentialProfileKind.UsernamePassword or CredentialProfileKind.Laps or CredentialProfileKind.SshKeyFile))
                {
                    throw new InvalidOperationException("The replacement profile is unavailable or incompatible with a selected location.");
                }
            }
        }

        SettingsOverrides defaults = workspace.GlobalDefaults;
        Dictionary<Guid, ConnectionDocument> files = workspace.Files.ToDictionary(file => file.Id);
        foreach (ProfileReferenceIssue issue in selected)
        {
            if (issue.Source.Kind == SettingsSourceKind.Global)
            {
                defaults = RepairOverrides(defaults, issue, action, replacement, snapshot, workspace);
                continue;
            }
            if (issue.Source.FileId is not { } fileId || !files.TryGetValue(fileId, out ConnectionDocument? document))
            {
                throw new InvalidOperationException("The selected connection file is no longer open.");
            }
            if (issue.Source.Kind == SettingsSourceKind.File)
            {
                files[fileId] = ConnectionDocumentEditor.EditFileSettings(document, RepairOverrides(document.Overrides, issue, action, replacement, snapshot, workspace));
                continue;
            }
            if (issue.Source.Kind != SettingsSourceKind.Node || issue.Source.NodeId is not { } nodeId)
            {
                throw new InvalidOperationException("The selected settings location is invalid.");
            }
            if (document.GroupsById.TryGetValue(nodeId, out ConnectionGroup? group))
            {
                files[fileId] = ConnectionDocumentEditor.EditGroup(document, nodeId, group.Name,
                    RepairOverrides(group.Overrides, issue, action, replacement, snapshot, workspace), group.Color);
            }
            else if (document.EntriesById.TryGetValue(nodeId, out var item))
            {
                files[fileId] = ConnectionDocumentEditor.EditEntry(document, item.Group.Id, nodeId, item.Entry.Name, item.Entry.Host,
                    RepairOverrides(item.Entry.Overrides, issue, action, replacement, snapshot, workspace));
            }
            else
            {
                throw new InvalidOperationException("The selected connection tree item no longer exists.");
            }
        }
        return new ConnectionWorkspace(workspace.Files.Select(file => files[file.Id]), defaults, workspace.GlobalProfiles);
    }

    private static SettingsOverrides RepairOverrides(SettingsOverrides original, ProfileReferenceIssue issue,
        MissingProfileRepairAction action, ProfileReference? replacement, ProtectedSecret[] secrets, ConnectionWorkspace workspace)
    {
        if (issue.SectionType is null)
        {
            ProfileSelection? credentials = action switch
            {
                MissingProfileRepairAction.Replace => new(replacement),
                MissingProfileRepairAction.NoCredentials => new(null),
                MissingProfileRepairAction.Inherit => null,
                _ => throw new InvalidOperationException("Invalid credential repair action.")
            };
            return new(original.Sections, credentials);
        }
        RdpGatewaySettings gateway = original.GetSection<RdpGatewaySettings>()
            ?? throw new InvalidOperationException("The gateway settings no longer exist.");
        SettingsSection[] other = [.. original.Sections.Where(section => section is not RdpGatewaySettings)];
        if (action == MissingProfileRepairAction.Inherit)
        {
            return new(other, original.Credentials);
        }
        RdpGatewayCredentials mode = RdpGatewayCredentials.Connection;
        if (replacement is not null)
        {
            CredentialProfile profile = replacement.FileId is null
                ? workspace.GlobalProfiles.First(item => item.Id == replacement.ProfileId)
                : workspace.Files.First(file => file.Id == replacement.FileId).Profiles.First(item => item.Id == replacement.ProfileId);
            mode = CredentialProfileKindResolver.GetKind(profile, replacement.FileId, secrets) == CredentialProfileKind.GatewayToken
                ? RdpGatewayCredentials.AccessToken : RdpGatewayCredentials.Profile;
        }
        return new([.. other, new RdpGatewaySettings(gateway.Usage, gateway.Hostname, mode, replacement)], original.Credentials);
    }
}
