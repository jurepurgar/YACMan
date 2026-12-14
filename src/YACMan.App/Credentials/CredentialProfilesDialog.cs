using System.Security;
using System.Text.Json;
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
            session.DeleteProfile(new(profile.Id, fileId));
            Reload();
        }
        catch (Exception ex) when (IsOperationError(ex))
        {
            MessageBox.Show(this, ex.Message, "Profile could not be deleted", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static bool IsOperationError(Exception ex) => ex is IOException or UnauthorizedAccessException or JsonException
        or ArgumentException or InvalidOperationException or NotSupportedException or SecurityException or KeyNotFoundException;
}
