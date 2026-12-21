using YACMan.Abstractions.Secrets;
using YACMan.App.Credentials;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;

namespace YACMan.App.Connections;

internal sealed class DefaultConnectionSettingsDialog : Form
{
    private readonly CredentialSettingsEditor credentials;
    private readonly RdpSettingsEditor rdp;
    private readonly SshSettingsEditor ssh;
    private readonly PowerShellSettingsEditor powerShell;
    private readonly SettingsOverrides original;

    public DefaultConnectionSettingsDialog(ProfileEditingService service)
    {
        Text = "Default connection settings";
        original = service.Workspace.GlobalDefaults;
        SettingsEditingContext context = new(service.Workspace, Guid.Empty, SettingsEditingLevel.Global, null, service);
        credentials = new(context, original.Credentials, service.Secrets);
        rdp = new(context, original, service.Secrets);
        ssh = new(context, original);
        powerShell = new(context, original);
        TabControl tabs = new();
        tabs.TabPages.Add(DialogLayout.Page("Credentials", credentials));
        tabs.TabPages.Add(DialogLayout.Page("RDP settings", rdp));
        tabs.TabPages.Add(DialogLayout.Page("SSH settings", ssh));
        tabs.TabPages.Add(DialogLayout.Page("PowerShell remoting", powerShell));
        DialogLayout.Initialize(this, tabs, null, Confirm_Click);
    }

    public SettingsOverrides ResultOverrides { get; private set; } = SettingsOverrides.Empty;
    public IReadOnlyList<ProtectedSecret> NewSecrets { get; private set; } = [];

    private void Confirm_Click(object? sender, EventArgs e)
    {
        try
        {
            SettingsOverrides sections = powerShell.Apply(ssh.Apply(rdp.Apply(original, original.Credentials)));
            (ProfileSelection? selection, ProtectedSecret? secret) = credentials.Read("Global credentials");
            ResultOverrides = Equals(selection, sections.Credentials) ? sections : new(sections.Sections, selection);
            NewSecrets = new[] { secret, rdp.NewSecret }.OfType<ProtectedSecret>().ToArray();
            DialogResult = DialogResult.OK;
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or SecretProtectionException)
        {
            MessageBox.Show(this, ex.Message, "Invalid settings", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
