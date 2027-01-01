using YACMan.Abstractions.Secrets;
using YACMan.App.Credentials;
using YACMan.App.Mcp;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;

namespace YACMan.App.Connections;

internal sealed class GroupEditDialog : Form
{
    private readonly TextBox nameBox = new() { Dock = DockStyle.Fill };
    private readonly ComboBox colorBox = new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, DrawMode = DrawMode.OwnerDrawFixed };
    private readonly CredentialSettingsEditor credentials;
    private readonly RdpSettingsEditor rdp;
    private readonly SshSettingsEditor ssh;
    private readonly PowerShellSettingsEditor powerShell;
    private readonly McpAccessSettingsEditor? mcpAccess;
    private readonly SettingsOverrides original;

    public GroupEditDialog(ProfileEditingService service, Guid fileId, bool mcpAvailable, ConnectionGroup? group = null, Guid? parentGroupId = null)
    {
        Text = group is null ? "Add group" : "Edit group";
        original = group?.Overrides ?? SettingsOverrides.Empty;
        SettingsEditingContext context = new(service.Workspace, fileId, SettingsEditingLevel.Group, parentGroupId, service);
        credentials = new(context, original.Credentials, service.Secrets);
        rdp = new(context, original, service.Secrets);
        ssh = new(context, original);
        powerShell = new(context, original);
        if (mcpAvailable)
        {
            mcpAccess = new(context, original);
        }
        nameBox.Text = group?.Name;
        colorBox.Items.Add("Default");
        foreach (GroupColor color in Enum.GetValues<GroupColor>())
        {
            colorBox.Items.Add(color);
        }
        colorBox.SelectedItem = group?.Color is { } selectedColor ? selectedColor : "Default";
        colorBox.DrawItem += ColorBox_DrawItem;
        TableLayoutPanel identity = DialogLayout.Fields();
        DialogLayout.AddRow(identity, "&Name:", nameBox);
        DialogLayout.AddRow(identity, "&Color:", colorBox);
        TabControl tabs = new();
        tabs.TabPages.Add(DialogLayout.Page("Credentials", credentials));
        tabs.TabPages.Add(DialogLayout.Page("RDP settings", rdp));
        tabs.TabPages.Add(DialogLayout.Page("SSH settings", ssh));
        tabs.TabPages.Add(DialogLayout.Page("PowerShell remoting", powerShell));
        if (mcpAccess is not null)
        {
            tabs.TabPages.Add(DialogLayout.Page("MCP access", mcpAccess));
        }
        DialogLayout.Initialize(this, tabs, identity, Confirm_Click);
    }

    public string ItemName => nameBox.Text.Trim();
    public GroupColor? Color => colorBox.SelectedItem is GroupColor color ? color : null;
    public SettingsOverrides ResultOverrides { get; private set; } = SettingsOverrides.Empty;
    public IReadOnlyList<ProtectedSecret> NewSecrets { get; private set; } = [];

    private void ColorBox_DrawItem(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0)
        {
            return;
        }
        e.DrawBackground();
        object item = colorBox.Items[e.Index] ?? throw new InvalidOperationException("The group color option cannot be null.");
        Color color = item is GroupColor selected ? TreeIcons.GroupColorValue(selected) : SystemColors.GrayText;
        int size = Math.Max(1, e.Bounds.Height - 6);
        using SolidBrush brush = new(color);
        e.Graphics.FillRectangle(brush, e.Bounds.Left + 3, e.Bounds.Top + 3, size, size);
        TextRenderer.DrawText(e.Graphics, item.ToString(), e.Font, new Rectangle(e.Bounds.Left + size + 8, e.Bounds.Top, e.Bounds.Width - size - 8, e.Bounds.Height), e.ForeColor, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        e.DrawFocusRectangle();
    }

    private void Confirm_Click(object? sender, EventArgs e)
    {
        if (string.IsNullOrWhiteSpace(nameBox.Text))
        {
            MessageBox.Show(this, "Enter a name.", "Required information", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        try
        {
            SettingsOverrides sections = powerShell.Apply(ssh.Apply(rdp.Apply(original, original.Credentials)));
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
            MessageBox.Show(this, ex.Message, "Invalid settings", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
