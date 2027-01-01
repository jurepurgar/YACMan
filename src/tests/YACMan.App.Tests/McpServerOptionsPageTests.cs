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
                using McpServerOptionsPage page = new(workspace, server);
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
