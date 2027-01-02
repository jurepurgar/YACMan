namespace YACMan.App.Connections;

internal sealed class PowerShellOutputDialog : Form
{
    public PowerShellOutputDialog(string title, string output)
    {
        Text = title;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        MinimumSize = new Size(600, 350);
        ClientSize = new Size(800, 500);
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.Font;
        TextBox text = new()
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Both,
            WordWrap = false,
            Font = new Font("Consolas", Font.Size),
            Text = output
        };
        Button close = new() { Text = "Close", AutoSize = true, DialogResult = DialogResult.OK };
        FlowLayoutPanel buttons = new() { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        buttons.Controls.Add(close);
        Controls.Add(text);
        Controls.Add(buttons);
        AcceptButton = CancelButton = close;
    }
}
