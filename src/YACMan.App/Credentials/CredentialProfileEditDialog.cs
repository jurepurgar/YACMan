using YACMan.Abstractions.Secrets;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;

namespace YACMan.App.Credentials;

internal sealed class CredentialProfileEditDialog : Form
{
    private readonly TextBox nameBox = new() { Dock = DockStyle.Fill };
    private readonly CredentialSettingsEditor credentials;
    private readonly Guid id;

    public CredentialProfileEditDialog(ConnectionWorkspace workspace, SecretStore secrets, Guid? fileId, CredentialProfile? profile)
    {
        Text = profile is null ? "Add credential profile" : "Edit credential profile";
        id = profile?.Id ?? Guid.NewGuid();
        nameBox.Text = profile?.Name;
        SettingsEditingContext context = new(workspace, fileId ?? Guid.Empty,
            fileId is null ? SettingsEditingLevel.Global : SettingsEditingLevel.File, null);
        ProfileSelection? selection = profile is null ? null : new(null, profile.Secret, profile.Laps);
        credentials = new(context, selection, secrets, true);
        TableLayoutPanel identity = DialogLayout.Fields();
        DialogLayout.AddRow(identity, "&Name:", nameBox);
        TabControl tabs = new();
        tabs.TabPages.Add(DialogLayout.Page("Credentials", credentials));
        DialogLayout.Initialize(this, tabs, identity, Confirm_Click);
    }

    public CredentialProfile? Result { get; private set; }
    public ProtectedSecret? NewSecret { get; private set; }

    private void Confirm_Click(object? sender, EventArgs e)
    {
        try
        {
            string name = nameBox.Text.Trim();
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            (ProfileSelection? selection, ProtectedSecret? secret) = credentials.Read(name);
            if (selection is null || (selection.DirectSecret is null && selection.Laps is null))
            {
                throw new ArgumentException("Select credentials for this profile.");
            }

            Result = new(id, name, selection.DirectSecret, selection.Laps);
            NewSecret = secret;
            DialogResult = DialogResult.OK;
        }
        catch (Exception ex) when (ex is ArgumentException or SecretProtectionException)
        {
            MessageBox.Show(this, ex.Message, "Invalid settings", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
