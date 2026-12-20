using YACMan.App;

namespace YACMan.App.Connections;

internal sealed class QuickConnectDialog : Form
{
    private readonly ComboBox protocolBox = new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Protocol" };
    private readonly TextBox hostBox = new() { Dock = DockStyle.Fill, AccessibleName = "Computer name" };

    public QuickConnectDialog()
    {
        Text = "Quick Connect";
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.Font;
        MinimumSize = new Size(420, 190);
        ClientSize = new Size(460, 190);
        protocolBox.Items.AddRange(["RDP", "SSH", "PowerShell"]);
        protocolBox.SelectedIndex = 0;

        TableLayoutPanel fields = DialogLayout.Fields();
        DialogLayout.AddRow(fields, "&Protocol:", protocolBox);
        DialogLayout.AddRow(fields, "&Computer name:", hostBox);
        FlowLayoutPanel buttons = new() { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        Button cancel = new() { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        Button connect = new() { Text = "&Connect", AutoSize = true };
        connect.Click += Confirm_Click;
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(connect);

        TableLayoutPanel layout = new() { Dock = DockStyle.Fill, Padding = new Padding(12), RowCount = 2, ColumnCount = 1 };
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.Controls.Add(fields, 0, 0);
        layout.Controls.Add(buttons, 0, 1);
        Controls.Add(layout);
        AcceptButton = connect;
        CancelButton = cancel;
        ActiveControl = hostBox;
    }

    public QuickConnectProtocol Protocol => protocolBox.SelectedIndex switch
    {
        0 => QuickConnectProtocol.Rdp,
        1 => QuickConnectProtocol.Ssh,
        2 => QuickConnectProtocol.PowerShell,
        _ => throw new InvalidOperationException("Select a connection protocol.")
    };

    public string Host => hostBox.Text.Trim();

    private void Confirm_Click(object? sender, EventArgs e)
    {
        if (string.IsNullOrWhiteSpace(hostBox.Text))
        {
            MessageBox.Show(this, "Enter a computer name.", "Required information", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        DialogResult = DialogResult.OK;
    }
}
