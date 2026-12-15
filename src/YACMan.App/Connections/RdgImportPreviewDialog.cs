using YACMan.Core.Import;

namespace YACMan.App.Connections;

internal sealed class RdgImportPreviewDialog : Form
{
    public RdgImportPreviewDialog(RdgImportResult result)
    {
        Text = "Import RDCMan file";
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        MinimumSize = new Size(520, 360);
        Size = new Size(740, 520);
        ShowInTaskbar = false;

        Label summary = new()
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            Text = $"{result.Data.Document.Name}: {result.GroupCount} groups, {result.ServerCount} servers.\n" +
                "A new YACMan file will be created. The RDG file will not be changed.\n" +
                "Review the conversion notes before continuing:"
        };
        TextBox details = new()
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            Dock = DockStyle.Fill,
            Text = string.Join(Environment.NewLine + Environment.NewLine, result.Warnings),
            AccessibleName = "Import conversion notes"
        };
        Button import = new() { Text = "Continue...", AutoSize = true, DialogResult = DialogResult.OK };
        Button cancel = new() { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        FlowLayoutPanel buttons = new() { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(import);
        TableLayoutPanel layout = new() { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 3 };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(summary, 0, 0);
        layout.Controls.Add(details, 0, 1);
        layout.Controls.Add(buttons, 0, 2);
        Controls.Add(layout);
        AcceptButton = import;
        CancelButton = cancel;
    }
}
