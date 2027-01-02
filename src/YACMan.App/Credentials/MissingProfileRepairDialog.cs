using System.Security;
using System.Text.Json;
using YACMan.Core.ConnectionSettings.Rdp;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;
using YACMan.Core.Storage;

namespace YACMan.App.Credentials;

internal sealed class MissingProfileRepairDialog : Form
{
    private readonly WorkspaceSession session;
    private readonly ProfileEditingService profileEditing;
    private readonly SecretStore secrets;
    private readonly ListBox locations = new() { Dock = DockStyle.Fill, SelectionMode = SelectionMode.MultiExtended, HorizontalScrollbar = true, AccessibleName = "Missing profile reference locations" };
    private readonly ComboBox action = new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Repair action" };
    private readonly ComboBox replacement = new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Replacement profile" };
    private readonly Label explanation = new() { Dock = DockStyle.Fill, AutoSize = true };
    private readonly Button apply = new() { Text = "Apply...", AutoSize = true };
    private readonly Button fileProfiles = new() { Text = "File profiles...", AutoSize = true };

    private sealed record LocationItem(ProfileReferenceIssue Issue, string Text)
    {
        public override string ToString() => Text;
    }
    private sealed record ActionOption(string Text, MissingProfileRepairAction Value)
    {
        public override string ToString() => Text;
    }
    private sealed record ProfileOption(string Text, ProfileReference Reference, CredentialProfileKind Kind)
    {
        public override string ToString() => Text;
    }

    public MissingProfileRepairDialog(WorkspaceSession session, ProfileEditingService profileEditing, SecretStore secrets)
    {
        this.session = session;
        this.profileEditing = profileEditing;
        this.secrets = secrets;
        Text = "Repair missing credential profiles";
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.Font;
        MinimumSize = new Size(700, 480);
        ClientSize = new Size(900, 600);

        TableLayoutPanel layout = new() { Dock = DockStyle.Fill, Padding = new Padding(10), RowCount = 6, ColumnCount = 2 };
        layout.ColumnStyles.Add(new(SizeType.AutoSize));
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        Label intro = new() { AutoSize = true, Dock = DockStyle.Fill, Text = "Select one or more locations for the same missing profile (Ctrl or Shift to select multiple). References remain unchanged until you apply a repair." };
        layout.Controls.Add(intro, 0, 0);
        layout.SetColumnSpan(intro, 2);
        layout.Controls.Add(locations, 0, 1);
        layout.SetColumnSpan(locations, 2);
        layout.Controls.Add(new Label { Text = "Action:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 2);
        layout.Controls.Add(action, 1, 2);
        layout.Controls.Add(new Label { Text = "Replacement:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 3);
        layout.Controls.Add(replacement, 1, 3);
        layout.Controls.Add(explanation, 0, 4);
        layout.SetColumnSpan(explanation, 2);
        FlowLayoutPanel buttons = new() { Dock = DockStyle.Fill, AutoSize = true };
        Button globalProfiles = new() { Text = "Global profiles...", AutoSize = true };
        Button close = new() { Text = "Close", AutoSize = true, DialogResult = DialogResult.Cancel };
        buttons.Controls.AddRange([apply, globalProfiles, fileProfiles, close]);
        layout.Controls.Add(buttons, 0, 5);
        layout.SetColumnSpan(buttons, 2);
        Controls.Add(layout);
        CancelButton = close;
        locations.SelectedIndexChanged += (_, _) => RefreshActions();
        action.SelectedIndexChanged += (_, _) => RefreshReplacement();
        replacement.SelectedIndexChanged += (_, _) => UpdateState();
        apply.Click += Apply_Click;
        globalProfiles.Click += (_, _) => ManageProfiles(null);
        fileProfiles.Click += (_, _) => ManageProfiles(SelectedIssues().First().Source.FileId);
        Reload();
    }

    private ProfileReferenceIssue[] SelectedIssues() => [.. locations.SelectedItems.Cast<LocationItem>().Select(item => item.Issue)];

    private void Reload()
    {
        ConnectionWorkspace workspace = session.Workspace;
        locations.Items.Clear();
        foreach (ProfileReferenceIssue issue in workspace.FindMissingProfiles().OrderBy(item => item.Reference.FileId).ThenBy(item => item.Reference.ProfileId))
        {
            string scope = issue.Reference.FileId is { } id ? $"File {id}" : "Global";
            string location = CredentialProfilesDialog.DescribeUsage(session, new(issue.Source, issue.SectionType)).Replace(Environment.NewLine, " ");
            int affected = CountAffected(workspace, issue);
            locations.Items.Add(new LocationItem(issue, $"{scope} / {issue.Reference.ProfileId}  |  {location}  |  {affected} server(s) use this setting"));
        }
        if (locations.Items.Count > 0)
        {
            locations.SelectedIndex = 0;
        }
        else
        {
            RefreshActions();
        }
    }

    private static int CountAffected(ConnectionWorkspace workspace, ProfileReferenceIssue issue)
    {
        int count = 0;
        foreach (ConnectionDocument file in workspace.Files)
        {
            foreach (ConnectionEntry entry in AllEntries(file.Groups))
            {
                SettingsSource? source = issue.SectionType is null ? workspace.ResolveCredentials(file.Id, entry.Id)?.Source
                    : issue.SectionType == typeof(RdpGatewaySettings) && entry.ConnectionType == ConnectionType.Rdp
                        ? workspace.ResolveSection<RdpGatewaySettings>(file.Id, entry.Id)?.Source : null;
                if (source == issue.Source)
                {
                    count++;
                }
            }
        }
        return count;
    }

    private static IEnumerable<ConnectionEntry> AllEntries(IEnumerable<ConnectionGroup> groups)
    {
        foreach (ConnectionGroup group in groups)
        {
            foreach (ConnectionEntry entry in group.Entries)
            {
                yield return entry;
            }
            foreach (ConnectionEntry entry in AllEntries(group.Groups))
            {
                yield return entry;
            }
        }
    }

    private void RefreshActions()
    {
        ProfileReferenceIssue[] selected = SelectedIssues();
        action.Items.Clear();
        bool valid = selected.Length > 0 && selected.All(item => item.Reference == selected[0].Reference &&
            (item.SectionType is null || item.SectionType == typeof(RdpGatewaySettings)));
        if (valid)
        {
            action.Items.Add(new ActionOption("Replace with a profile", MissingProfileRepairAction.Replace));
            action.Items.Add(new ActionOption("Inherit from parent", MissingProfileRepairAction.Inherit));
            if (selected.All(item => item.SectionType is null))
            {
                action.Items.Add(new ActionOption("No credentials", MissingProfileRepairAction.NoCredentials));
            }
            if (selected.All(item => item.SectionType == typeof(RdpGatewaySettings)))
            {
                action.Items.Add(new ActionOption("Use connection credentials for gateway", MissingProfileRepairAction.GatewayConnectionCredentials));
            }
            action.SelectedIndex = 0;
        }
        RefreshReplacement();
    }

    private void RefreshReplacement()
    {
        ProfileReferenceIssue[] selected = SelectedIssues();
        replacement.Items.Clear();
        if (selected.Length > 0 && action.SelectedItem is ActionOption { Value: MissingProfileRepairAction.Replace })
        {
            ConnectionWorkspace workspace = session.Workspace;
            ProtectedSecret[] snapshot = [.. secrets.Snapshot()];
            foreach (CredentialProfile profile in workspace.GlobalProfiles)
            {
                AddIfCompatible(profile, null, selected, snapshot);
            }
            if (selected.All(item => item.Source.FileId == selected[0].Source.FileId) && selected[0].Source.FileId is { } fileId)
            {
                foreach (CredentialProfile profile in workspace.Files.First(file => file.Id == fileId).Profiles)
                {
                    AddIfCompatible(profile, fileId, selected, snapshot);
                }
            }
            if (replacement.Items.Count > 0)
            {
                replacement.SelectedIndex = 0;
            }
        }
        UpdateState();
    }

    private void AddIfCompatible(CredentialProfile profile, Guid? fileId, ProfileReferenceIssue[] selected, ProtectedSecret[] snapshot)
    {
        CredentialProfileKind kind = CredentialProfileKindResolver.GetKind(profile, fileId, snapshot);
        if (selected.All(item => item.SectionType == typeof(RdpGatewaySettings)
            ? kind is CredentialProfileKind.UsernamePassword or CredentialProfileKind.GatewayToken
            : kind is CredentialProfileKind.UsernamePassword or CredentialProfileKind.Laps or CredentialProfileKind.SshKeyFile))
        {
            replacement.Items.Add(new ProfileOption($"{profile.Name} - {(fileId is null ? "Global" : "Connection file")} - {kind}", new(profile.Id, fileId), kind));
        }
    }

    private void UpdateState()
    {
        ProfileReferenceIssue[] selected = SelectedIssues();
        bool replacing = action.SelectedItem is ActionOption { Value: MissingProfileRepairAction.Replace };
        replacement.Enabled = replacing;
        apply.Enabled = selected.Length > 0 && action.SelectedItem is ActionOption && (!replacing || replacement.SelectedItem is ProfileOption);
        fileProfiles.Enabled = selected.Length > 0 && selected[0].Source.FileId is not null && selected.All(item => item.Source.FileId == selected[0].Source.FileId);
        explanation.Text = selected.Length == 0 ? "No missing references selected."
            : action.SelectedItem is null ? "Select locations for the same missing profile and a supported settings section."
            : action.SelectedItem is ActionOption { Value: MissingProfileRepairAction.Inherit }
                ? "Inheritance may use different credentials. For gateway settings, the entire gateway section is inherited."
                : replacing && replacement.Items.Count == 0 ? "No compatible profiles are available for all selected locations. Manage profiles to create one."
                : replacing && replacement.SelectedItem is ProfileOption { Kind: CredentialProfileKind.SshKeyFile }
                    ? "SSH keys cannot be used for RDP or PowerShell. Check every affected server and operation before applying."
                    : "Changes to global defaults are saved immediately. Save affected connection files to keep their changes.";
    }

    private void ManageProfiles(Guid? fileId)
    {
        using CredentialProfilesDialog dialog = new(session, profileEditing, fileId);
        dialog.ShowDialog(this);
        Reload();
    }

    private void Apply_Click(object? sender, EventArgs e)
    {
        ProfileReferenceIssue[] selected = SelectedIssues();
        if (action.SelectedItem is not ActionOption chosen)
        {
            return;
        }
        ProfileReference? reference = chosen.Value == MissingProfileRepairAction.Replace ? (replacement.SelectedItem as ProfileOption)?.Reference : null;
        string affected = string.Join(Environment.NewLine, locations.SelectedItems.Cast<LocationItem>().Select(item => item.Text));
        string choice = chosen.Value == MissingProfileRepairAction.Replace ? replacement.SelectedItem?.ToString() ?? "No profile selected" : chosen.Text;
        string warning = chosen.Value == MissingProfileRepairAction.Inherit
            ? "\nInheritance may use different credentials; inheriting gateway settings replaces the whole gateway section."
            : replacement.SelectedItem is ProfileOption { Kind: CredentialProfileKind.SshKeyFile } && chosen.Value == MissingProfileRepairAction.Replace
                ? "\nSSH keys cannot be used for RDP or PowerShell. Check all affected servers and operations." : "";
        if (MessageBox.Show(this, $"Apply '{choice}' to {selected.Length} reference(s)?\n\n{affected}\n\nOther references will remain unchanged. Global settings are saved immediately; save connection files separately.{warning}",
            "Confirm profile repair", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }
        try
        {
            session.RepairMissingProfiles(selected, chosen.Value, reference);
            Reload();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException or NotSupportedException or SecurityException or KeyNotFoundException)
        {
            MessageBox.Show(this, $"The repair could not be completed. Refresh the list and review any changes already applied.\n\n{ex.Message}",
                "Profile repair", MessageBoxButtons.OK, MessageBoxIcon.Error);
            Reload();
        }
    }
}
