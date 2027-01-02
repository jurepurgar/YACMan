namespace YACMan.App;

internal sealed class WhatsNewDialog : Form
{
    private readonly CheckBox suppress = new() { AutoSize = true, Text = "Don't show this again" };

    public WhatsNewDialog(string notes, bool suppressWhatsNew)
    {
        Text = $"What's New in YACMan {ReleaseNotes.CurrentVersion}";
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = false;
        MaximizeBox = false;
        AutoScaleMode = AutoScaleMode.Font;
        MinimumSize = new Size(480, 340);
        ClientSize = new Size(640, 440);
        suppress.Checked = suppressWhatsNew;

        RichTextBox content = new()
        {
            AccessibleName = "Release notes",
            Dock = DockStyle.Fill,
            ReadOnly = true,
            ScrollBars = RichTextBoxScrollBars.Vertical,
            BackColor = SystemColors.Window,
            Text = notes
        };
        Button close = new() { Text = "Close", AutoSize = true, DialogResult = DialogResult.OK };
        FlowLayoutPanel buttons = new() { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        buttons.Controls.Add(close);
        TableLayoutPanel layout = new() { Dock = DockStyle.Fill, Padding = new Padding(10), RowCount = 3, ColumnCount = 1 };
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.Controls.Add(content, 0, 0);
        layout.Controls.Add(suppress, 0, 1);
        layout.Controls.Add(buttons, 0, 2);
        Controls.Add(layout);
        AcceptButton = close;
        CancelButton = close;
    }

    public bool SuppressWhatsNew => suppress.Checked;
}
