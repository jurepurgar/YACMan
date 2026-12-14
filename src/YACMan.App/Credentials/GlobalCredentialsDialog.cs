using YACMan.Abstractions.Secrets;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;

namespace YACMan.App.Credentials;

internal sealed class GlobalCredentialsDialog : Form
{
    private readonly CredentialSettingsEditor credentials;
    private readonly SettingsOverrides original;

    public GlobalCredentialsDialog(ConnectionWorkspace workspace, SecretStore secrets)
    {
        Text = "Global credentials";
        original = workspace.GlobalDefaults;
        credentials = new(new(workspace, Guid.Empty, SettingsEditingLevel.Global, null), original.Credentials, secrets);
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
            (ProfileSelection? selection, ProtectedSecret? secret) = credentials.Read("Global credentials");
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
