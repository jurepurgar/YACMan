using System.Security;
using System.Text.Json;
using YACMan.Core.ConnectionSettings.Rdp;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;
using YACMan.Core.Storage;

namespace YACMan.App.Credentials;

internal sealed class CredentialProfilesDialog : Form
{
    private readonly WorkspaceSession session;
    private readonly SecretStore secrets;
    private readonly Guid? fileId;
    private readonly ListBox profiles = new() { Dock = DockStyle.Fill, DisplayMember = nameof(CredentialProfile.Name) };
    private readonly Button edit = new() { Text = "Edit...", AutoSize = true };
    private readonly Button delete = new() { Text = "Delete...", AutoSize = true };

    public CredentialProfilesDialog(WorkspaceSession session, SecretStore secrets, Guid? fileId)
    {
        this.session = session;
        this.secrets = secrets;
        this.fileId = fileId;
        Text = fileId is null ? "Global credential profiles" : "File credential profiles";
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        ShowInTaskbar = false;
        MinimumSize = new Size(480, 340);
        ClientSize = new Size(560, 420);
        AutoScaleMode = AutoScaleMode.Font;
        TableLayoutPanel layout = new() { Dock = DockStyle.Fill, Padding = new Padding(10), RowCount = 2, ColumnCount = 1 };
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.Controls.Add(profiles, 0, 0);
        FlowLayoutPanel buttons = new() { Dock = DockStyle.Fill, AutoSize = true };
        Button add = new() { Text = "Add...", AutoSize = true };
        Button close = new() { Text = "Close", AutoSize = true, DialogResult = DialogResult.Cancel };
        buttons.Controls.AddRange([add, edit, delete, close]);
        layout.Controls.Add(buttons, 0, 1);
        Controls.Add(layout);
        CancelButton = close;
        add.Click += (_, _) => EditProfile(null);
        edit.Click += (_, _) => EditProfile(profiles.SelectedItem as CredentialProfile);
        delete.Click += Delete_Click;
        profiles.SelectedIndexChanged += (_, _) => UpdateButtons();
        Reload();
    }

    private void Reload(Guid? selected = null)
    {
        IReadOnlyList<CredentialProfile> items = fileId is { } id
            ? session.Workspace.Files.First(file => file.Id == id).Profiles : session.Workspace.GlobalProfiles;
        profiles.Items.Clear();
        foreach (CredentialProfile item in items)
        {
            profiles.Items.Add(item);
        }

        if (selected is { } profileId)
        {
            profiles.SelectedItem = items.FirstOrDefault(item => item.Id == profileId);
        }

        UpdateButtons();
    }

    private void UpdateButtons() => edit.Enabled = delete.Enabled = profiles.SelectedItem is CredentialProfile;

    private void EditProfile(CredentialProfile? profile)
    {
        using CredentialProfileEditDialog dialog = new(session.Workspace, secrets, fileId, profile);
        if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Result is not { } result)
        {
            return;
        }

        try
        {
            session.SaveProfile(fileId, result, dialog.NewSecret);
            Reload(result.Id);
        }
        catch (Exception ex) when (IsOperationError(ex))
        {
            MessageBox.Show(this, ex.Message, "Profile could not be saved", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void Delete_Click(object? sender, EventArgs e)
    {
        if (profiles.SelectedItem is not CredentialProfile profile)
        {
            return;
        }

        ProfileReference reference = new(profile.Id, fileId);
        IReadOnlyList<ProfileReferenceUsage> usages = session.Workspace.FindProfileReferences(reference);
        if (usages.Count != 0)
        {
            ShowReferences(profile.Name, usages);
            return;
        }

        string message = $"Delete profile '{profile.Name}'?";
        if (fileId is null)
        {
            message += "\n\nClosed or unavailable files are not checked and may retain broken references.";
        }

        if (MessageBox.Show(this, message, "Delete profile", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }

        try
        {
            session.DeleteProfile(reference);
            Reload();
        }
        catch (Exception ex) when (IsOperationError(ex))
        {
            MessageBox.Show(this, ex.Message, "Profile could not be deleted", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ShowReferences(string profileName, IReadOnlyList<ProfileReferenceUsage> usages)
    {
        using Form dialog = new()
        {
            Text = "Profile could not be deleted",
            StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false,
            ShowInTaskbar = false,
            AutoScaleMode = AutoScaleMode.Font,
            MinimumSize = new Size(480, 300),
            ClientSize = new Size(700, 420)
        };
        Label explanation = new()
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            Text = $"Profile '{profileName}' is referenced in the following settings. Remove these references before deleting it.\n" +
                "Only explicit references in global settings and open files are listed."
        };
        TextBox details = new()
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Both,
            WordWrap = false,
            AccessibleName = "Profile reference locations",
            Text = string.Join(Environment.NewLine + Environment.NewLine, usages.Select(DescribeUsage))
        };
        Button close = new() { Text = "Close", AutoSize = true, DialogResult = DialogResult.OK };
        FlowLayoutPanel buttons = new() { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        buttons.Controls.Add(close);
        TableLayoutPanel layout = new() { Dock = DockStyle.Fill, Padding = new Padding(10), RowCount = 3, ColumnCount = 1 };
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.Controls.Add(explanation, 0, 0);
        layout.Controls.Add(details, 0, 1);
        layout.Controls.Add(buttons, 0, 2);
        dialog.Controls.Add(layout);
        dialog.AcceptButton = close;
        dialog.CancelButton = close;
        dialog.ShowDialog(this);
    }

    private string DescribeUsage(ProfileReferenceUsage usage)
    {
        string setting = usage.SectionType == typeof(RdpGatewaySettings) ? "RDP gateway credentials"
            : usage.SectionType is null ? "Credentials" : usage.SectionType.Name;
        if (usage.Source.Kind == SettingsSourceKind.Global)
        {
            return $"Global default settings - {setting}";
        }

        RestoredConnectionFile file = session.Files.First(item => item.Document.Id == usage.Source.FileId);
        string location = usage.Source.Kind == SettingsSourceKind.File
            ? "File settings" : FindNodeLocationOrNull(file.Document.Groups, usage.Source.NodeId!.Value, [])
                ?? throw new InvalidOperationException("The referenced connection tree item could not be found.");
        return $"{file.Document.Name} ({file.Path}){Environment.NewLine}  {location} - {setting}";
    }

    private static string? FindNodeLocationOrNull(IEnumerable<ConnectionGroup> groups, Guid nodeId, List<string> parents)
    {
        foreach (ConnectionGroup group in groups)
        {
            parents.Add(group.Name);
            if (group.Id == nodeId)
            {
                return $"Group: {string.Join(" / ", parents)} [ID: {group.Id}]";
            }
            ConnectionEntry? entry = group.Entries.FirstOrDefault(item => item.Id == nodeId);
            if (entry is not null)
            {
                return $"Server: {string.Join(" / ", parents)} / {entry.Name} [ID: {entry.Id}]";
            }
            string? found = FindNodeLocationOrNull(group.Groups, nodeId, parents);
            if (found is not null)
            {
                return found;
            }
            parents.RemoveAt(parents.Count - 1);
        }
        return null;
    }

    private static bool IsOperationError(Exception ex) => ex is IOException or UnauthorizedAccessException or JsonException
        or ArgumentException or InvalidOperationException or NotSupportedException or SecurityException or KeyNotFoundException;
}
