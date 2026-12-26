using YACMan.Core.ConnectionTree;

namespace YACMan.App;

internal sealed class OptionsDialog : Form
{
    private readonly ComboBox sortOrder = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly PictureBox connectedColorPreview = new()
    {
        AccessibleDescription = "Preview of the active connection icon color.",
        AccessibleName = "Active connection icon color preview",
        AccessibleRole = AccessibleRole.Graphic,
        Margin = new Padding(3, 4, 3, 3),
        Size = new Size(40, 40),
        SizeMode = PictureBoxSizeMode.CenterImage
    };
    private readonly PictureBox disconnectedColorPreview = new()
    {
        AccessibleDescription = "Preview of the inactive connection icon color.",
        AccessibleName = "Inactive connection icon color preview",
        AccessibleRole = AccessibleRole.Graphic,
        Margin = new Padding(3, 4, 3, 3),
        Size = new Size(40, 40),
        SizeMode = PictureBoxSizeMode.CenterImage
    };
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
    private int? connectedIconColorArgb;
    private int? disconnectedIconColorArgb;

    public OptionsDialog(ServerSortOrder current, int? connectedIconColorArgb, int? disconnectedIconColorArgb)
    {
        Text = "Options";
        this.connectedIconColorArgb = connectedIconColorArgb;
        this.disconnectedIconColorArgb = disconnectedIconColorArgb;
        sortOrder.Items.AddRange(["Name", "Status (connected first)"]);
        sortOrder.SelectedIndex = current switch
        {
            ServerSortOrder.Name => 0,
            ServerSortOrder.Status => 1,
            _ => throw new ArgumentOutOfRangeException(nameof(current))
        };
        TableLayoutPanel treeFields = DialogLayout.Fields();
        DialogLayout.AddRow(treeFields, "Server sort order:", sortOrder);
        TableLayoutPanel colorFields = DialogLayout.Fields();
        DialogLayout.AddRow(colorFields, "Active icon color:", CreateColorEditor(connectedColorPreview, connectedColorValue,
            chooseConnectedColor));
        DialogLayout.AddRow(colorFields, "Inactive icon color:", CreateColorEditor(disconnectedColorPreview, disconnectedColorValue,
            chooseDisconnectedColor));
        chooseConnectedColor.Click += (_, _) => ChooseIconColor(connected: true);
        chooseDisconnectedColor.Click += (_, _) => ChooseIconColor(connected: false);
        UpdateColorEditors();
        DpiChanged += (_, _) => UpdateColorEditors();
        TabControl tabs = new();
        tabs.TabPages.Add(DialogLayout.Page("Tree", treeFields));
        tabs.TabPages.Add(DialogLayout.Page("Colors", colorFields));
        DialogLayout.Initialize(this, tabs, null, Confirm_Click);
    }

    public ServerSortOrder ServerSortOrder { get; private set; }
    public int? ConnectedIconColorArgb => connectedIconColorArgb;
    public int? DisconnectedIconColorArgb => disconnectedIconColorArgb;

    private static FlowLayoutPanel CreateColorEditor(PictureBox preview, Label value, Button choose)
    {
        FlowLayoutPanel editor = new()
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            Margin = Padding.Empty,
            WrapContents = false
        };
        editor.Controls.Add(preview);
        editor.Controls.Add(value);
        editor.Controls.Add(choose);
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
        if (connected)
        {
            connectedIconColorArgb = dialog.Color.ToArgb();
        }
        else
        {
            disconnectedIconColorArgb = dialog.Color.ToArgb();
        }
        UpdateColorEditors();
    }

    private void UpdateColorEditors()
    {
        UpdateColorEditor(connectedColorPreview, connectedColorValue, connectedIconColorArgb, connected: true);
        UpdateColorEditor(disconnectedColorPreview, disconnectedColorValue, disconnectedIconColorArgb, connected: false);
    }

    private void UpdateColorEditor(PictureBox preview, Label value, int? colorArgb, bool connected)
    {
        Image? previous = preview.Image;
        preview.Image = TreeIcons.CreateEntryPreview(DeviceDpi, connected, connectedIconColorArgb, disconnectedIconColorArgb);
        previous?.Dispose();
        Color color = colorArgb is { } argb
            ? Color.FromArgb(argb)
            : connected ? TreeIcons.DefaultConnectedColor : TreeIcons.DefaultDisconnectedColor;
        string colorName = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        value.Text = colorArgb is null ? $"{colorName} (default)" : colorName;
        preview.AccessibleDescription = value.Text;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            DisposePreview(connectedColorPreview);
            DisposePreview(disconnectedColorPreview);
        }
        base.Dispose(disposing);
    }

    private static void DisposePreview(PictureBox preview)
    {
        Image? image = preview.Image;
        preview.Image = null;
        image?.Dispose();
    }

    private void Confirm_Click(object? sender, EventArgs e)
    {
        ServerSortOrder = sortOrder.SelectedIndex switch
        {
            0 => ServerSortOrder.Name,
            1 => ServerSortOrder.Status,
            _ => throw new InvalidOperationException("Select a server sort order.")
        };
        DialogResult = DialogResult.OK;
    }
}
