namespace YACMan.App;

internal static class DialogLayout
{
    public static TableLayoutPanel Fields()
    {
        TableLayoutPanel layout = new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, ColumnCount = 2 };
        layout.ColumnStyles.Add(new(SizeType.AutoSize));
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        return layout;
    }

    public static Label AddRow(TableLayoutPanel layout, string text, Control control)
    {
        int row = layout.RowCount++;
        layout.RowStyles.Add(new(SizeType.AutoSize));
        Label label = new() { Text = text, AutoSize = true, Anchor = AnchorStyles.Left };
        layout.Controls.Add(label, 0, row);
        control.Dock = DockStyle.Fill;
        layout.Controls.Add(control, 1, row);
        return label;
    }

    public static TabPage Page(string title, Control content)
    {
        TabPage page = new(title) { Padding = new Padding(10), AutoScroll = true };
        page.Controls.Add(content);
        return page;
    }

    public static void Initialize(Form form, TabControl tabs, Control? identity, EventHandler confirm)
    {
        form.StartPosition = FormStartPosition.CenterParent;
        form.MinimizeBox = false;
        form.MaximizeBox = false;
        form.ShowInTaskbar = false;
        form.MinimumSize = new Size(610, 500);
        form.ClientSize = new Size(720, 650);
        form.AutoScaleMode = AutoScaleMode.Font;
        TableLayoutPanel layout = new() { Dock = DockStyle.Fill, Padding = new Padding(10), RowCount = 3, ColumnCount = 1 };
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        if (identity is not null)
        {
            layout.Controls.Add(identity, 0, 0);
        }

        tabs.Dock = DockStyle.Fill;
        layout.Controls.Add(tabs, 0, 1);
        FlowLayoutPanel buttons = new() { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill };
        Button cancel = new() { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        Button ok = new() { Text = "OK", AutoSize = true };
        ok.Click += confirm;
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);
        layout.Controls.Add(buttons, 0, 2);
        form.Controls.Add(layout);
        form.AcceptButton = ok;
        form.CancelButton = cancel;
    }
}
