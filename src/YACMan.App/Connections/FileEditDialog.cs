using YACMan.Abstractions.Secrets;
using YACMan.App.Credentials;
using YACMan.App.Mcp;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;

namespace YACMan.App.Connections;

internal sealed class FileEditDialog : Form
{
    private readonly TextBox nameBox = new() { Dock = DockStyle.Fill };
    private readonly CredentialSettingsEditor credentials;
    private readonly RdpSettingsEditor rdp;
    private readonly SshSettingsEditor ssh;
    private readonly PowerShellSettingsEditor powerShell;
    private readonly McpAccessSettingsEditor? mcpAccess;
    private readonly SecretProtectionEditor secretProtection;
    private readonly SettingsOverrides original;

    public FileEditDialog(ProfileEditingService service, ConnectionDocument file, bool mcpAvailable)
    {
        Text = "Edit file";
        original = file.Overrides;
        SettingsEditingContext context = new(service.Workspace, file.Id, SettingsEditingLevel.File, null, service);
        secretProtection = new(context, original, service.Secrets);
        context.SecretProtectionConfigurationDraft = secretProtection.GetEffectiveConfiguration;
        credentials = new(context, original.Credentials, service.Secrets);
        rdp = new(context, original, service.Secrets);
        ssh = new(context, original);
        powerShell = new(context, original);
        if (mcpAvailable)
        {
            mcpAccess = new(context, original);
        }
        nameBox.Text = file.Name;
        TableLayoutPanel identity = DialogLayout.Fields();
        DialogLayout.AddRow(identity, "&Name:", nameBox);
        TabControl tabs = new();
        tabs.TabPages.Add(DialogLayout.Page("Credentials", credentials));
        tabs.TabPages.Add(DialogLayout.Page("RDP settings", rdp));
        tabs.TabPages.Add(DialogLayout.Page("SSH settings", ssh));
        tabs.TabPages.Add(DialogLayout.Page("PowerShell remoting", powerShell));
        if (mcpAccess is not null)
        {
            tabs.TabPages.Add(DialogLayout.Page("MCP access", mcpAccess));
        }
        tabs.TabPages.Add(DialogLayout.Page("Secret protection", secretProtection));
        DialogLayout.Initialize(this, tabs, identity, Confirm_Click);
    }

    public string ItemName => nameBox.Text.Trim();
    public SettingsOverrides ResultOverrides { get; private set; } = SettingsOverrides.Empty;
    public IReadOnlyList<ProtectedSecret> NewSecrets { get; private set; } = [];

    private void Confirm_Click(object? sender, EventArgs e)
    {
        if (string.IsNullOrWhiteSpace(nameBox.Text))
        {
            MessageBox.Show(this, "Enter a name.", "Required information", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        try
        {
            SettingsOverrides sections = powerShell.Apply(ssh.Apply(rdp.Apply(secretProtection.Apply(original), original.Credentials)));
            if (mcpAccess is not null)
            {
                sections = mcpAccess.Apply(sections);
            }
            (ProfileSelection? selection, ProtectedSecret? secret) = credentials.Read("File credentials");
            ResultOverrides = Equals(selection, sections.Credentials) ? sections : new(sections.Sections, selection);
            NewSecrets = [.. new[] { secret, rdp.NewSecret }.OfType<ProtectedSecret>()];
            DialogResult = DialogResult.OK;
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or SecretProtectionException)
        {
            MessageBox.Show(this, ex.Message, "Invalid settings", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
