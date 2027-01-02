using YACMan.Abstractions.Secrets;
using YACMan.App.Credentials;
using YACMan.App.Mcp;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;

namespace YACMan.App.Connections;

internal sealed class ConnectionEditDialog : Form
{
    private readonly TextBox nameBox = new() { Dock = DockStyle.Fill };
    private readonly TextBox hostBox = new() { Dock = DockStyle.Fill };
    private readonly ComboBox typeBox = new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TabControl tabs = new();
    private readonly TabPage rdpPage, sshPage, powerShellPage;
    private readonly CredentialSettingsEditor credentials;
    private readonly RdpSettingsEditor rdp;
    private readonly SshSettingsEditor ssh;
    private readonly PowerShellSettingsEditor powerShell;
    private readonly McpAccessSettingsEditor? mcpAccess;
    private readonly SettingsOverrides original;
    private string previousName = string.Empty;

    public ConnectionEditDialog(ProfileEditingService service, Guid fileId, Guid groupId, bool mcpAvailable, ConnectionEntry? entry = null)
    {
        Text = entry is null ? "Add server" : "Edit server";
        original = entry?.Overrides ?? SettingsOverrides.Empty;
        SettingsEditingContext context = new(service.Workspace, fileId, SettingsEditingLevel.Connection, groupId, service);
        credentials = new(context, original.Credentials, service.Secrets);
        rdp = new(context, original, service.Secrets);
        ssh = new(context, original);
        powerShell = new(context, original);
        if (mcpAvailable)
        {
            mcpAccess = new(context, original);
        }
        rdpPage = DialogLayout.Page("RDP settings", rdp);
        sshPage = DialogLayout.Page("SSH settings", ssh);
        powerShellPage = DialogLayout.Page("PowerShell remoting", powerShell);
        nameBox.Text = entry?.Name;
        hostBox.Text = entry?.Host;
        previousName = nameBox.Text;
        nameBox.TextChanged += NameBox_TextChanged;
        typeBox.Items.AddRange([ConnectionType.Rdp, ConnectionType.Ssh]);
        typeBox.SelectedItem = entry?.ConnectionType ?? ConnectionType.Rdp;
        typeBox.Enabled = entry is null;
        TableLayoutPanel general = DialogLayout.Fields();
        DialogLayout.AddRow(general, "Display &name:", nameBox);
        DialogLayout.AddRow(general, "&Host:", hostBox);
        DialogLayout.AddRow(general, "&Type:", typeBox);
        int row = general.RowCount++;
        general.RowStyles.Add(new(SizeType.AutoSize));
        general.Controls.Add(credentials, 0, row);
        general.SetColumnSpan(credentials, 2);
        tabs.TabPages.Add(DialogLayout.Page("General", general));
        typeBox.SelectedIndexChanged += (_, _) => UpdateProtocolTabs();
        UpdateProtocolTabs();
        if (mcpAccess is not null)
        {
            tabs.TabPages.Add(DialogLayout.Page("MCP access", mcpAccess));
        }
        DialogLayout.Initialize(this, tabs, null, Confirm_Click);
    }

    public string ItemName => nameBox.Text.Trim();
    public string Host => hostBox.Text.Trim();
    public ConnectionType ConnectionType => (ConnectionType)typeBox.SelectedItem!;
    public SettingsOverrides ResultOverrides { get; private set; } = SettingsOverrides.Empty;
    public IReadOnlyList<ProtectedSecret> NewSecrets { get; private set; } = [];

    private void NameBox_TextChanged(object? sender, EventArgs e)
    {
        if (string.Equals(hostBox.Text, previousName, StringComparison.Ordinal))
        {
            hostBox.Text = nameBox.Text;
        }
        previousName = nameBox.Text;
    }

    private void UpdateProtocolTabs()
    {
        if (ConnectionType == ConnectionType.Rdp)
        {
            tabs.TabPages.Remove(sshPage);
            if (!tabs.TabPages.Contains(rdpPage))
            {
                tabs.TabPages.Add(rdpPage);
            }
            if (!tabs.TabPages.Contains(powerShellPage))
            {
                tabs.TabPages.Add(powerShellPage);
            }
        }
        else
        {
            tabs.TabPages.Remove(rdpPage);
            tabs.TabPages.Remove(powerShellPage);
            if (!tabs.TabPages.Contains(sshPage))
            {
                tabs.TabPages.Add(sshPage);
            }
        }
    }

    private void Confirm_Click(object? sender, EventArgs e)
    {
        if (string.IsNullOrWhiteSpace(nameBox.Text) || string.IsNullOrWhiteSpace(hostBox.Text))
        {
            MessageBox.Show(this, "Enter a name and host.", "Required information", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        try
        {
            SettingsOverrides sections = rdp.Apply(original, original.Credentials);
            if (ConnectionType == ConnectionType.Ssh)
            {
                sections = ssh.Apply(sections);
            }
            else
            {
                sections = powerShell.Apply(sections);
            }
            if (mcpAccess is not null)
            {
                sections = mcpAccess.Apply(sections);
            }
            (ProfileSelection? selection, ProtectedSecret? secret) = credentials.Read(ItemName);
            ResultOverrides = Equals(selection, sections.Credentials) ? sections : new(sections.Sections, selection);
            NewSecrets = [.. new[] { secret, rdp.NewSecret }.OfType<ProtectedSecret>()];
            DialogResult = DialogResult.OK;
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or SecretProtectionException)
        {
            NewSecrets = [];
            MessageBox.Show(this, ex.Message, "Invalid settings", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            rdpPage.Dispose();
            sshPage.Dispose();
            powerShellPage.Dispose();
        }
        base.Dispose(disposing);
    }
}
