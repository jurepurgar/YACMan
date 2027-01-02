using System.Drawing;
using System.Windows.Forms;
using Xunit;
using YACMan.App.Credentials;
using YACMan.App.Mcp;
using YACMan.App.Mcp.Tools;
using YACMan.Core.ConnectionSettings.Mcp;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;
using YACMan.Core.Storage;

namespace YACMan.App.Tests;

public sealed class McpGlobalToolsTests
{
    [Fact]
    public void GlobalCeilingBlocksEveryLocallyAllowedAction()
    {
        using SecretStore secrets = new([]);
        Guid fileId = Guid.NewGuid(), serverId = Guid.NewGuid();
        ConnectionEntry server = new(serverId, "Server", ConnectionType.Ssh, "localhost");
        ConnectionDocument file = new(fileId, "File", [new ConnectionGroup(Guid.NewGuid(), "Group", [server])],
            new([new McpAccessSettings(true, McpToolIds.Actions)]));
        McpWorkspaceState denied = new(new([file]), secrets, []);
        McpWorkspaceState allowed = denied with { AllowedTools = McpToolIds.All };
        foreach (string tool in McpToolIds.Actions)
        {
            Assert.Throws<UnauthorizedAccessException>(() => denied.GetAllowedServer(fileId, serverId, tool));
            Assert.Same(server, allowed.GetAllowedServer(fileId, serverId, tool).Server);
        }
    }

    [Fact]
    public async Task InheritedMcpAccessValuesAreDisplayedWithoutDiscardingLocalDraft()
    {
        TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Thread thread = new(() =>
        {
            string root = Path.Combine(Path.GetTempPath(), $"YACManMcpInheritance-{Guid.NewGuid():N}");
            string statePath = Path.Combine(root, "state.json");
            string filePath = Path.Combine(root, "connections.yacman");
            try
            {
                Directory.CreateDirectory(root);
                using SecretStore secrets = new([]);
                JsonFileStorage storage = new();
                WorkspaceSession workspace = WorkspaceSession.Load(statePath, storage, secrets);
                workspace.UpdateMcpSettings(false, 0, allowedTools: [.. McpToolIds.ReadOnly, McpToolIds.RunCommand]);
                Guid fileId = Guid.NewGuid(), groupId = Guid.NewGuid();
                McpAccessSettings inherited = new(true, [McpToolIds.RunCommand]);
                McpAccessSettings local = new(false, []);
                ConnectionEntry entry = new(Guid.NewGuid(), "Server", ConnectionType.Ssh, "localhost", new([local]));
                ConnectionGroup group = new(groupId, "Group", [entry], new([inherited]));
                ConnectionDocument document = new(fileId, "File", [group]);
                storage.SaveConnection(filePath, new(document, []));
                workspace.Open(filePath);
                ProfileEditingService service = new(workspace, secrets, _ => { });
                SettingsEditingContext context = new(workspace.Workspace, fileId, SettingsEditingLevel.Connection, groupId, service);
                using McpAccessSettingsEditor editor = new(context, entry.Overrides);
                TableLayoutPanel fields = Assert.IsType<TableLayoutPanel>(Assert.Single(editor.Controls.Cast<Control>()));
                CheckBox inherit = Assert.IsType<CheckBox>(fields.GetControlFromPosition(1, 0));
                CheckBox visibility = Assert.IsType<CheckBox>(fields.GetControlFromPosition(1, 3));
                CheckedListBox tools = Assert.IsType<CheckedListBox>(fields.GetControlFromPosition(1, 4));
                int runCommand = tools.Items.Cast<object>().ToList().FindIndex(item => item.ToString() == McpToolIds.RunCommand);
                inherit.Checked = true;

                Assert.True(visibility.Checked);
                Assert.True(tools.GetItemChecked(runCommand));
                inherit.Checked = false;
                Assert.False(visibility.Checked);
                Assert.False(tools.GetItemChecked(runCommand));
                inherit.Checked = true;
                Assert.True(visibility.Checked);
                Assert.True(tools.GetItemChecked(runCommand));
                inherit.Checked = false;
                Assert.False(visibility.Checked);
                Assert.False(tools.GetItemChecked(runCommand));
                inherit.Checked = true;
                Assert.Null(editor.Apply(entry.Overrides).GetSection<McpAccessSettings>());
                completion.SetResult();
            }
            catch (Exception ex)
            {
                completion.SetException(ex);
            }
            finally
            {
                File.Delete(filePath);
                File.Delete(statePath);
                Directory.Delete(root);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completion.Task;
    }

    [Fact]
    public async Task OptionsRequireConfirmationAndSaveOnlyOnApply()
    {
        TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Thread thread = new(() =>
        {
            string path = Path.Combine(Path.GetTempPath(), $"YACManToolsTest-{Guid.NewGuid():N}.json");
            try
            {
                using SecretStore secrets = new([]);
                JsonFileStorage storage = new();
                WorkspaceSession workspace = WorkspaceSession.Load(path, storage, secrets);
                McpApproval approval = new(_ => Task.FromResult(McpApprovalMode.ApproveEveryCall));
                McpPowerShellRunner powerShell = new(null!, approval);
                McpFileRunner files = new(null!, powerShell, null!, approval);
                McpServerService server = new(new McpConnectionTreeTool(_ => Task.FromResult(new McpConnectionTree([])), approval),
                    new McpEventLogTools(powerShell), new McpFileTools(files), new McpCommandTools(null!, null!, null!, approval),
                    (_, _) => Task.FromResult(false), isAvailable: true);
                List<string> warnings = [];
                bool accept = false;
                using McpServerOptionsPage page = new(workspace, server, message => { warnings.Add(message); return accept; });
                TableLayoutPanel fields = Assert.IsType<TableLayoutPanel>(Assert.Single(page.Controls.Cast<Control>()));
                CheckedListBox list = Assert.Single(fields.Controls.OfType<CheckedListBox>());
                Label guidance = Assert.IsType<Label>(fields.GetControlFromPosition(1, fields.GetRow(list) - 1));
                Assert.Contains("MCP clients", guidance.Text);
                Assert.Contains("file, group or server", guidance.Text);
                Assert.Empty(warnings);
                Assert.Equal(McpToolIds.ReadOnly, list.CheckedItems.Cast<string>());
                int tree = list.Items.IndexOf(McpToolIds.ReadConnectionTree);
                list.SetItemChecked(tree, false);
                Assert.True(list.GetItemChecked(tree));
                Assert.Empty(warnings);
                foreach (string tool in McpToolIds.All)
                {
                    list.SelectedIndex = list.Items.IndexOf(tool);
                    Assert.Equal(McpToolTips.Describe(tool), list.AccessibleDescription);
                    Assert.DoesNotContain("not recognized", list.AccessibleDescription);
                }
                int edit = list.Items.IndexOf(McpToolIds.EditFile);
                int command = list.Items.IndexOf(McpToolIds.RunCommand);
                list.SetItemChecked(edit, true);
                Assert.False(list.GetItemChecked(edit));
                Assert.Contains("not responsible", Assert.Single(warnings));
                accept = true;
                list.SetItemChecked(edit, true);
                list.SetItemChecked(command, true);
                Assert.Contains("almost anything", warnings[^1]);
                Assert.Contains("review every agent-generated command", warnings[^1], StringComparison.OrdinalIgnoreCase);
                Assert.Contains("not responsible", warnings[^1]);
                Assert.Equal(McpToolIds.ReadOnly, workspace.McpAllowedTools);
                Assert.True(page.ApplyPendingSettingsAsync().GetAwaiter().GetResult());
                Assert.Contains(McpToolIds.ReadConnectionTree, storage.LoadApplication(path).Settings.McpAllowedTools);
                Assert.Contains(McpToolIds.EditFile, storage.LoadApplication(path).Settings.McpAllowedTools);
                Assert.Contains(McpToolIds.RunCommand, storage.LoadApplication(path).Settings.McpAllowedTools);
                list.SetItemChecked(command, false);
                accept = false;
                list.SetItemChecked(command, true);
                Assert.False(list.GetItemChecked(command));
                Assert.Contains(McpToolIds.RunCommand, workspace.McpAllowedTools);

                workspace.UpdateMcpSettings(false, 0, allowedTools: McpToolIds.ReadOnly);
                SettingsOverrides local = new([new McpAccessSettings(true, [McpToolIds.RunCommand])]);
                ProfileEditingService service = new(workspace, secrets, _ => { });
                SettingsEditingContext context = new(workspace.Workspace, Guid.NewGuid(), SettingsEditingLevel.File, null, service);
                using McpAccessSettingsEditor editor = new(context, local);
                TableLayoutPanel editorFields = Assert.IsType<TableLayoutPanel>(Assert.Single(editor.Controls.Cast<Control>()));
                CheckBox visibility = Assert.IsType<CheckBox>(editorFields.GetControlFromPosition(1, 3));
                Assert.Equal("Make servers available to MCP clients", visibility.Text);
                Label localGuidance = Assert.IsType<Label>(editorFields.GetControlFromPosition(1, 5));
                Assert.Contains("A checked tool becomes available if enabled globally", localGuidance.Text);
                CheckedListBox localTools = Assert.IsType<CheckedListBox>(editorFields.GetControlFromPosition(1, 4));
                int localCommand = localTools.Items.Cast<object>().ToList().FindIndex(item => item.ToString() == "run_command (disabled globally)");
                int localUpload = localTools.Items.Cast<object>().ToList().FindIndex(item => item.ToString() == "copy_file_to_server (disabled globally)");
                int localRead = localTools.Items.Cast<object>().ToList().FindIndex(item => item.ToString() == McpToolIds.ReadFile);
                Assert.True(localTools.GetItemChecked(localCommand));
                localTools.SelectedIndex = localCommand;
                Assert.Equal(McpToolTips.Describe(McpToolIds.RunCommand), localTools.AccessibleDescription);
                localTools.SetItemChecked(localCommand, false);
                Assert.True(localTools.GetItemChecked(localCommand));
                localTools.SetItemChecked(localUpload, true);
                Assert.False(localTools.GetItemChecked(localUpload));
                localTools.SetItemChecked(localRead, true);
                Assert.True(localTools.GetItemChecked(localRead));
                SettingsOverrides savedOverrides = editor.Apply(local);
                McpAccessSettings savedLocal = Assert.IsType<McpAccessSettings>(savedOverrides.GetSection<McpAccessSettings>());
                Assert.Contains(McpToolIds.RunCommand, savedLocal.AllowedToolIds);
                Assert.Contains(McpToolIds.ReadFile, savedLocal.AllowedToolIds);
                Assert.DoesNotContain(McpToolIds.CopyFileToServer, savedLocal.AllowedToolIds);

                workspace.UpdateMcpSettings(false, 0, allowedTools: [.. McpToolIds.ReadOnly, McpToolIds.RunCommand]);
                using McpAccessSettingsEditor reenabledEditor = new(context, savedOverrides);
                TableLayoutPanel reenabledFields = Assert.IsType<TableLayoutPanel>(Assert.Single(reenabledEditor.Controls.Cast<Control>()));
                CheckedListBox reenabledTools = Assert.IsType<CheckedListBox>(reenabledFields.GetControlFromPosition(1, 4));
                int reenabledCommand = reenabledTools.Items.Cast<object>().ToList().FindIndex(item => item.ToString() == McpToolIds.RunCommand);
                Assert.True(reenabledTools.GetItemChecked(reenabledCommand));
                reenabledTools.SetItemChecked(reenabledCommand, false);
                Assert.False(reenabledTools.GetItemChecked(reenabledCommand));
                Assert.DoesNotContain(McpToolIds.RunCommand, reenabledEditor.Apply(savedOverrides).GetSection<McpAccessSettings>()!.AllowedToolIds);

                using HoverList hoverList = new() { Height = 100, Width = 300 };
                hoverList.Items.AddRange([McpToolIds.ReadFile, McpToolIds.RunCommand]);
                hoverList.CreateControl();
                ToolTip tooltip = McpToolTips.Attach(hoverList, item => (string)item);
                hoverList.MoveToItem(0);
                Assert.Equal(McpToolTips.Describe(McpToolIds.ReadFile), tooltip.GetToolTip(hoverList));
                hoverList.MoveToItem(1);
                Assert.Equal(McpToolTips.Describe(McpToolIds.RunCommand), tooltip.GetToolTip(hoverList));
                hoverList.LeaveList();
                Assert.True(string.IsNullOrEmpty(tooltip.GetToolTip(hoverList)));
                completion.SetResult();
            }
            catch (Exception ex)
            {
                completion.SetException(ex);
            }
            finally
            {
                File.Delete(path);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completion.Task;
    }

    private sealed class HoverList : CheckedListBox
    {
        public void MoveToItem(int index)
        {
            Rectangle bounds = GetItemRectangle(index);
            OnMouseMove(new MouseEventArgs(MouseButtons.None, 0, bounds.Left + 2, bounds.Top + 2, 0));
        }

        public void LeaveList() => OnMouseLeave(EventArgs.Empty);
    }
}
