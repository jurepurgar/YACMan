namespace YACMan.App.Connections;

internal sealed class ReconnectServersDialog : Form
{
    private readonly ListView servers = new()
    {
        Dock = DockStyle.Fill,
        View = View.Details,
        CheckBoxes = true,
        FullRowSelect = true,
        HideSelection = false,
        AccessibleName = "Previously connected servers"
    };
    private readonly Button connect = new() { Text = "&Connect", AutoSize = true, DialogResult = DialogResult.OK, Enabled = false };

    public ReconnectServersDialog(IEnumerable<TreeNode> nodes)
    {
        Text = "Reconnect servers";
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.Font;
        MinimumSize = new Size(480, 300);
        ClientSize = new Size(650, 400);
        servers.Columns.Add("Server", 200);
        servers.Columns.Add("Group", 380);
        foreach (TreeNode node in nodes)
        {
            ListViewItem item = new(node.Text) { Tag = node };
            item.SubItems.Add(node.Parent?.FullPath ?? "");
            servers.Items.Add(item);
        }
        servers.ItemChecked += (_, _) => connect.Enabled = servers.CheckedItems.Count > 0;
        ToolStripButton selectAll = new("Select &all") { DisplayStyle = ToolStripItemDisplayStyle.Text };
        ToolStripButton clearAll = new("C&lear all") { DisplayStyle = ToolStripItemDisplayStyle.Text };
        selectAll.Click += (_, _) => SetAllChecked(true);
        clearAll.Click += (_, _) => SetAllChecked(false);
        Button cancel = new() { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        ToolStrip selectionButtons = new() { Dock = DockStyle.Fill, GripStyle = ToolStripGripStyle.Hidden, RenderMode = ToolStripRenderMode.System, TabStop = true };
        selectionButtons.Items.Add(selectAll);
        selectionButtons.Items.Add(clearAll);
        FlowLayoutPanel buttons = new() { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(connect);
        TableLayoutPanel layout = new() { Dock = DockStyle.Fill, Padding = new Padding(10), RowCount = 4, ColumnCount = 1 };
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.Controls.Add(new Label { Text = "Select previously connected servers to reconnect:", AutoSize = true, Dock = DockStyle.Fill }, 0, 0);
        layout.Controls.Add(selectionButtons, 0, 1);
        layout.Controls.Add(servers, 0, 2);
        layout.Controls.Add(buttons, 0, 3);
        Controls.Add(layout);
        AcceptButton = connect;
        CancelButton = cancel;
    }

    private void SetAllChecked(bool isChecked)
    {
        servers.BeginUpdate();
        try
        {
            foreach (ListViewItem item in servers.Items)
            {
                item.Checked = isChecked;
            }
        }
        finally
        {
            servers.EndUpdate();
        }
    }

    public IReadOnlyList<TreeNode> SelectedServers => [.. servers.CheckedItems.Cast<ListViewItem>().Select(item => (TreeNode)item.Tag!)];
}
