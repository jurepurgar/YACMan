using YACMan.Abstractions.Secrets;
using YACMan.App.Credentials;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;

namespace YACMan.App.Connections;

internal sealed class FileEditDialog : Form
{
    private readonly CredentialSettingsEditor credentials;
    private readonly SettingsOverrides original;

    public FileEditDialog(ConnectionWorkspace workspace, ConnectionDocument file, SecretStore secrets)
    {
        Text = "Edit file";
        original = file.Overrides;
        SettingsEditingContext context = new(workspace, file.Id, SettingsEditingLevel.File, null);
        credentials = new(context, original.Credentials, secrets);
        TabControl tabs = new();
        tabs.TabPages.Add(DialogLayout.Page("Credentials", credentials));
        DialogLayout.Initialize(this, tabs, null, Confirm_Click);
    }

    public SettingsOverrides ResultOverrides { get; private set; } = SettingsOverrides.Empty;
    public ProtectedSecret? NewSecret { get; private set; }

    private void Confirm_Click(object? sender, EventArgs e)
    {
        try
        {
            (ProfileSelection? selection, ProtectedSecret? secret) = credentials.Read("File credentials");
            ResultOverrides = Equals(selection, original.Credentials) ? original : new(original.Sections, selection);
            NewSecret = secret;
            DialogResult = DialogResult.OK;
        }
        catch (Exception ex) when (ex is ArgumentException or SecretProtectionException)
        {
            MessageBox.Show(this, ex.Message, "Invalid settings", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
