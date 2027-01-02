using System.Drawing;
using System.Windows.Forms;
using Xunit;
using YACMan.App.Mcp;
using YACMan.App.Mcp.Tools;
using YACMan.Core.ConnectionSettings.Mcp;
using YACMan.Core.Secrets;
using YACMan.Core.Storage;

namespace YACMan.App.Tests;

public sealed class McpServerOptionsPageTests
{
    [Fact]
    public async Task ApprovalDescriptionFollowsSelectedMode()
    {
        TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Thread thread = new(() =>
        {
            try
            {
                using SecretStore secrets = new([]);
                string path = Path.Combine(Path.GetTempPath(), $"YACManOptionsTest-{Guid.NewGuid():N}.json");
                WorkspaceSession workspace = WorkspaceSession.Load(path, new JsonFileStorage(), secrets);
                McpApproval approval = new(_ => Task.FromResult(McpApprovalMode.ApproveEveryCall));
                McpPowerShellRunner powerShell = new(null!, approval);
                McpFileRunner files = new(null!, powerShell, null!, approval);
                McpServerService server = new(new McpConnectionTreeTool(_ => Task.FromResult(new McpConnectionTree([])), approval),
                    new McpEventLogTools(powerShell), new McpFileTools(files), new McpCommandTools(null!, null!, null!, approval),
                    (_, _) => Task.FromResult(false), isAvailable: true);
                using OptionsDialog dialog = new(workspace.ServerSortOrder, workspace.ConnectedIconColorArgb, workspace.DisconnectedIconColorArgb,
                    workspace.UseModernVisualStyles, workspace.ShowSessionTabs, workspace, server);
                Assert.Equal(770, dialog.ClientSize.Width);
                Assert.False(dialog.MinimizeBox);
                Assert.False(dialog.MaximizeBox);
                Assert.Equal(FormBorderStyle.Sizable, dialog.FormBorderStyle);
                TableLayoutPanel outer = Assert.IsType<TableLayoutPanel>(Assert.Single(dialog.Controls.Cast<Control>()));
                TabControl tabs = Assert.Single(outer.Controls.OfType<TabControl>());
                tabs.SelectedTab = tabs.TabPages.Cast<TabPage>().Single(tab => tab.Text == "MCP");
                McpServerOptionsPage page = Assert.IsType<McpServerOptionsPage>(Assert.Single(tabs.SelectedTab.Controls.Cast<Control>()));
                TableLayoutPanel fields = Assert.IsType<TableLayoutPanel>(Assert.Single(page.Controls.Cast<Control>()));
                ComboBox selector = Assert.IsType<ComboBox>(fields.GetControlFromPosition(1, 7));
                Label description = Assert.IsType<Label>(fields.GetControlFromPosition(1, 8));
                Assert.Contains("every tool call", description.Text);
                selector.SelectedIndex = 1;
                Assert.Contains("not marked read-only", description.Text);
                selector.SelectedIndex = 2;
                Assert.Contains("run_command", description.Text);
                Assert.DoesNotContain("unclassified", description.Text);
                Assert.Contains("replacing local files or remote files", description.Text);
                selector.SelectedIndex = 3;
                Assert.Contains("Do not ask for approval", description.Text);
                Assert.Equal(McpApprovalMode.ApproveEveryCall, workspace.McpApprovalMode);

                Label clientDescription = Assert.IsType<Label>(fields.GetControlFromPosition(1, 5));
                CheckedListBox tools = Assert.Single(fields.Controls.OfType<CheckedListBox>());
                Label toolsDescription = Assert.IsType<Label>(fields.GetControlFromPosition(1, fields.GetRow(tools) - 1));
                Label[] descriptions = [clientDescription, description, toolsDescription];
                dialog.Show();
                Application.DoEvents();
                int previousWidth = 0;
                foreach (int width in new[] { 1050, 620, 770, 1050 })
                {
                    dialog.ClientSize = new Size(width, 650);
                    dialog.PerformLayout();
                    tabs.PerformLayout();
                    tabs.SelectedTab.PerformLayout();
                    page.PerformLayout();
                    fields.PerformLayout();
                    int currentWidth = fields.GetColumnWidths()[1];
                    if (previousWidth != 0 && width == 620)
                    {
                        Assert.True(currentWidth < previousWidth);
                    }
                    if (width == 1050)
                    {
                        Assert.True(currentWidth > 520);
                    }
                    foreach (Label label in descriptions)
                    {
                        Assert.Equal(0, label.MaximumSize.Width);
                        Assert.Equal(currentWidth - label.Margin.Horizontal, label.Width);
                        Assert.True(label.Right <= fields.ClientSize.Width);
                        Assert.True(label.Height >= label.GetPreferredSize(new Size(label.Width, 0)).Height);
                        Control next = fields.GetControlFromPosition(1, fields.GetRow(label) + 1)!;
                        Assert.True(label.Bottom <= next.Top);
                    }
                    previousWidth = currentWidth;
                }
                completion.SetResult();
            }
            catch (Exception ex)
            {
                completion.SetException(ex);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completion.Task;
    }
}
