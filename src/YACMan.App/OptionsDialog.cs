using YACMan.App.Mcp;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Storage;

namespace YACMan.App;

internal sealed class OptionsDialog : Form
{
    private readonly ComboBox sortOrder = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly CheckBox useModernVisualStyles = new() { AutoSize = true, Text = "Use modern visual styles (restart required)" };
    private readonly CheckBox showSessionTabs = new() { AutoSize = true, Text = "Show session tabs" };
    private readonly CheckBox suppressWhatsNew = new() { AutoSize = true, Text = "Don't show What's New after updates" };
    private readonly McpServerOptionsPage? mcpOptions;
    private readonly PictureBox connectedRdpPreview = CreatePreview("Active RDP icon color preview");
    private readonly PictureBox connectedSshPreview = CreatePreview("Active SSH icon color preview");
    private readonly PictureBox disconnectedRdpPreview = CreatePreview("Inactive RDP icon color preview");
    private readonly PictureBox disconnectedSshPreview = CreatePreview("Inactive SSH icon color preview");
    private readonly Label connectedColorValue = new()
    {
        AutoEllipsis = true,
        Margin = new Padding(3, 4, 8, 3),
        Size = new Size(145, 40),
        TextAlign = ContentAlignment.MiddleLeft
    };
    private readonly Label disconnectedColorValue = new()
    {
        AutoEllipsis = true,
        Margin = new Padding(3, 4, 8, 3),
        Size = new Size(145, 40),
        TextAlign = ContentAlignment.MiddleLeft
    };
    private readonly Button chooseConnectedColor = new()
    {
        AccessibleName = "Choose active connection icon color",
        AutoSize = true,
        Margin = new Padding(3, 11, 3, 3),
        Text = "Choose..."
    };
    private readonly Button chooseDisconnectedColor = new()
    {
        AccessibleName = "Choose inactive connection icon color",
        AutoSize = true,
        Margin = new Padding(3, 11, 3, 3),
        Text = "Choose..."
    };
    private readonly Button resetConnectedColor = new()
    {
        AccessibleName = "Reset active connection icon color to default",
        AutoSize = true,
        Margin = new Padding(3, 11, 3, 3),
        Text = "Reset"
    };
    private readonly Button resetDisconnectedColor = new()
    {
        AccessibleName = "Reset inactive connection icon color to default",
        AutoSize = true,
        Margin = new Padding(3, 11, 3, 3),
        Text = "Reset"
    };
    private int? connectedIconColorArgb;
    private int? disconnectedIconColorArgb;

    public OptionsDialog(ServerSortOrder current, int? connectedIconColorArgb, int? disconnectedIconColorArgb,
        bool useModernVisualStyles, bool showSessionTabs, WorkspaceSession workspace, McpServerService mcpServer)
    {
        Text = "Options";
        this.connectedIconColorArgb = connectedIconColorArgb;
        this.disconnectedIconColorArgb = disconnectedIconColorArgb;
        this.useModernVisualStyles.Checked = useModernVisualStyles;
        this.showSessionTabs.Checked = showSessionTabs;
        suppressWhatsNew.Checked = workspace.SuppressWhatsNew;
        if (mcpServer.IsAvailable)
        {
            mcpOptions = new(workspace, mcpServer);
        }
        sortOrder.Items.AddRange(["Name", "Status (connected first)"]);
        sortOrder.SelectedIndex = current switch
        {
            ServerSortOrder.Name => 0,
            ServerSortOrder.Status => 1,
            _ => throw new ArgumentOutOfRangeException(nameof(current))
        };
        TableLayoutPanel treeFields = DialogLayout.Fields();
        DialogLayout.AddRow(treeFields, "Server sort order:", sortOrder);
        TableLayoutPanel generalFields = DialogLayout.Fields();
        DialogLayout.AddRow(generalFields, "Updates:", suppressWhatsNew);
        TableLayoutPanel appearanceFields = DialogLayout.Fields();
        DialogLayout.AddRow(appearanceFields, "Style:", this.useModernVisualStyles);
        DialogLayout.AddRow(appearanceFields, "Sessions:", this.showSessionTabs);
        DialogLayout.AddRow(appearanceFields, "Active icon color:", CreateColorEditor(connectedRdpPreview, connectedSshPreview,
            connectedColorValue, chooseConnectedColor, resetConnectedColor));
        DialogLayout.AddRow(appearanceFields, "Inactive icon color:", CreateColorEditor(disconnectedRdpPreview, disconnectedSshPreview,
            disconnectedColorValue, chooseDisconnectedColor, resetDisconnectedColor));
        chooseConnectedColor.Click += (_, _) => ChooseIconColor(connected: true);
        chooseDisconnectedColor.Click += (_, _) => ChooseIconColor(connected: false);
        resetConnectedColor.Click += (_, _) => SetIconColor(connected: true, null);
        resetDisconnectedColor.Click += (_, _) => SetIconColor(connected: false, null);
        UpdateColorEditors();
        DpiChanged += (_, _) => UpdateColorEditors();
        TabControl tabs = new();
        tabs.TabPages.Add(DialogLayout.Page("General", generalFields));
        tabs.TabPages.Add(DialogLayout.Page("Tree", treeFields));
        tabs.TabPages.Add(DialogLayout.Page("Appearance", appearanceFields));
        if (mcpOptions is not null)
        {
            tabs.TabPages.Add(DialogLayout.Page("MCP", mcpOptions));
        }
        DialogLayout.Initialize(this, tabs, null, Confirm_Click);
        ClientSize = new Size(770, ClientSize.Height);
    }

    public ServerSortOrder ServerSortOrder { get; private set; }
    public int? ConnectedIconColorArgb => connectedIconColorArgb;
    public int? DisconnectedIconColorArgb => disconnectedIconColorArgb;
    public bool UseModernVisualStyles => useModernVisualStyles.Checked;
    public bool ShowSessionTabs => showSessionTabs.Checked;
    public bool SuppressWhatsNew => suppressWhatsNew.Checked;

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (mcpOptions?.IsBusy == true)
        {
            e.Cancel = true;
        }
        base.OnFormClosing(e);
    }

    private static PictureBox CreatePreview(string accessibleName) => new()
    {
        AccessibleName = accessibleName,
        AccessibleRole = AccessibleRole.Graphic,
        Margin = new Padding(3, 4, 3, 3),
        Size = new Size(40, 40),
        SizeMode = PictureBoxSizeMode.CenterImage
    };

    private static FlowLayoutPanel CreateColorEditor(PictureBox rdpPreview, PictureBox sshPreview, Label value, Button choose, Button reset)
    {
        FlowLayoutPanel editor = new()
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            Margin = Padding.Empty,
            WrapContents = false
        };
        editor.Controls.Add(rdpPreview);
        editor.Controls.Add(sshPreview);
        editor.Controls.Add(value);
        editor.Controls.Add(choose);
        editor.Controls.Add(reset);
        return editor;
    }

    private void ChooseIconColor(bool connected)
    {
        int? current = connected ? connectedIconColorArgb : disconnectedIconColorArgb;
        Color defaultColor = connected ? TreeIcons.DefaultConnectedColor : TreeIcons.DefaultDisconnectedColor;
        using ColorDialog dialog = new()
        {
            Color = current is { } argb ? Color.FromArgb(argb) : defaultColor,
            FullOpen = true
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }
        SetIconColor(connected, dialog.Color.ToArgb());
    }

    private void SetIconColor(bool connected, int? colorArgb)
    {
        if (connected)
        {
            connectedIconColorArgb = colorArgb;
        }
        else
        {
            disconnectedIconColorArgb = colorArgb;
        }
        UpdateColorEditors();
    }

    private void UpdateColorEditors()
    {
        UpdateColorEditor(connectedRdpPreview, connectedSshPreview, connectedColorValue, resetConnectedColor, connectedIconColorArgb, connected: true);
        UpdateColorEditor(disconnectedRdpPreview, disconnectedSshPreview, disconnectedColorValue, resetDisconnectedColor, disconnectedIconColorArgb, connected: false);
    }

    private void UpdateColorEditor(PictureBox rdpPreview, PictureBox sshPreview, Label value, Button reset, int? colorArgb, bool connected)
    {
        UpdatePreview(rdpPreview, ConnectionType.Rdp, connected);
        UpdatePreview(sshPreview, ConnectionType.Ssh, connected);
        Color color = colorArgb is { } argb
            ? Color.FromArgb(argb)
            : connected ? TreeIcons.DefaultConnectedColor : TreeIcons.DefaultDisconnectedColor;
        string colorName = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        value.Text = colorArgb is null ? $"{colorName} (default)" : colorName;
        rdpPreview.AccessibleDescription = value.Text;
        sshPreview.AccessibleDescription = value.Text;
        reset.Enabled = colorArgb is not null;
    }

    private void UpdatePreview(PictureBox preview, ConnectionType type, bool connected)
    {
        Image? previous = preview.Image;
        preview.Image = TreeIcons.CreateEntryPreview(DeviceDpi, type, connected, connectedIconColorArgb, disconnectedIconColorArgb);
        previous?.Dispose();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            DisposePreview(connectedRdpPreview);
            DisposePreview(connectedSshPreview);
            DisposePreview(disconnectedRdpPreview);
            DisposePreview(disconnectedSshPreview);
        }
        base.Dispose(disposing);
    }

    private static void DisposePreview(PictureBox preview)
    {
        Image? image = preview.Image;
        preview.Image = null;
        image?.Dispose();
    }

    private async void Confirm_Click(object? sender, EventArgs e)
    {
        if (mcpOptions is not null && (mcpOptions.IsBusy || !await mcpOptions.ApplyPendingSettingsAsync()))
        {
            return;
        }

        ServerSortOrder = sortOrder.SelectedIndex switch
        {
            0 => ServerSortOrder.Name,
            1 => ServerSortOrder.Status,
            _ => throw new InvalidOperationException("Select a server sort order.")
        };
        DialogResult = DialogResult.OK;
    }
}
