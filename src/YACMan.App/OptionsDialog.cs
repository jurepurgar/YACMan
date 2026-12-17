using YACMan.Core.ConnectionTree;

namespace YACMan.App;

internal sealed class OptionsDialog : Form
{
    private readonly ComboBox sortOrder = new() { DropDownStyle = ComboBoxStyle.DropDownList };

    public OptionsDialog(ServerSortOrder current)
    {
        Text = "Options";
        sortOrder.Items.AddRange(["Name", "Status (connected first)"]);
        sortOrder.SelectedIndex = current switch
        {
            ServerSortOrder.Name => 0,
            ServerSortOrder.Status => 1,
            _ => throw new ArgumentOutOfRangeException(nameof(current))
        };
        TableLayoutPanel fields = DialogLayout.Fields();
        DialogLayout.AddRow(fields, "Server sort order:", sortOrder);
        TabControl tabs = new();
        tabs.TabPages.Add(DialogLayout.Page("Tree", fields));
        DialogLayout.Initialize(this, tabs, null, Confirm_Click);
    }

    public ServerSortOrder ServerSortOrder { get; private set; }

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
