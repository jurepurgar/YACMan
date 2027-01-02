using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using Xunit;
using YACMan.App.Connections;
using YACMan.App.Credentials;
using YACMan.App.Mcp;
using YACMan.App.Mcp.Tools;
using YACMan.Core.ConnectionSettings.Mcp;
using YACMan.Core.ConnectionSettings.Ssh;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;
using YACMan.Core.Storage;

namespace YACMan.App.Tests;

public sealed class McpStartupTests
{
    [Fact]
    public void SwitchIsRecognizedWithoutRemovingConnectionFiles()
    {
        StartupOptions options = StartupOptions.Parse(["first.yacman", "--ENABLE-MCP", "second.yacman", "--enable-mcp"]);
        Assert.True(options.McpAvailable);
        Assert.Equal(["first.yacman", "second.yacman"], options.Files);
    }

    [Fact]
    public void WithoutExactSwitchMcpIsUnavailableAndArgumentsArePreserved()
    {
        StartupOptions options = StartupOptions.Parse(["--enable-mcp.yacman", "first.yacman"]);
        Assert.False(options.McpAvailable);
        Assert.Equal(["--enable-mcp.yacman", "first.yacman"], options.Files);
        Assert.False(StartupOptions.Parse([]).McpAvailable);
    }

    [Fact]
    public async Task DesignerConstructorDoesNotCreateRuntimeMcpService()
    {
        TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Thread thread = new(() =>
        {
            try
            {
                using MainForm form = new();
                FieldInfo service = typeof(MainForm).GetField("mcpServer", BindingFlags.NonPublic | BindingFlags.Instance)!;
                Assert.Null(service.GetValue(form));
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

    [Fact]
    public async Task CredentialAndHostKeyPromptsCloseWhenCancellationIsRequested()
    {
        TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Thread thread = new(() =>
        {
            try
            {
                ProtectedSecret secret = new(new(Guid.NewGuid()), SecretKind.UsernamePassword, "Test", username: "user");
                using CancellationTokenSource secretCancellation = new();
                using SecretPromptDialog secretDialog = new(new(secret, SecretPromptReason.NotSaved), secretCancellation.Token);
                secretDialog.Shown += (_, _) => secretCancellation.Cancel();
                Assert.Equal(DialogResult.Cancel, secretDialog.ShowDialog());

                SshHostKey key = new("host", 22, "ssh-ed25519", [1, 2, 3]);
                SshHostKeyDecision decision = new(SshHostKeyStatus.Unknown, null, null);
                using CancellationTokenSource hostKeyCancellation = new();
                using SshHostKeyDialog hostKeyDialog = new(key, decision, hostKeyCancellation.Token);
                hostKeyDialog.Shown += (_, _) => hostKeyCancellation.Cancel();
                Assert.Equal(DialogResult.Cancel, hostKeyDialog.ShowDialog());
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

    [Fact]
    public async Task ServerRefusesToStartWithoutSwitch()
    {
        await using McpServerService server = CreateServer(isAvailable: false);
        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => server.StartAsync(McpServerService.SelectFreePort()));
        Assert.Contains("--enable-mcp", error.Message);
        Assert.False(server.IsRunning);
        Assert.Equal(0, server.Port);
    }

    [Fact]
    public async Task UnavailableSettingsPreserveSavedEnabledState()
    {
        TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Thread thread = new(() =>
        {
            string path = Path.Combine(Path.GetTempPath(), $"YACManMcpStartup-{Guid.NewGuid():N}.json");
            try
            {
                using SecretStore secrets = new([]);
                WorkspaceSession workspace = WorkspaceSession.Load(path, new JsonFileStorage(), secrets);
                workspace.UpdateMcpSettings(true, 43751);
                using OptionsDialog hidden = new(workspace.ServerSortOrder, workspace.ConnectedIconColorArgb, workspace.DisconnectedIconColorArgb,
                    workspace.UseModernVisualStyles, workspace.ShowSessionTabs, workspace, CreateServer(isAvailable: false));
                Assert.DoesNotContain("MCP", Tabs(hidden));
                Assert.True(workspace.McpEnabled);
                Assert.Equal(43751, workspace.McpPort);
                WorkspaceSession reloaded = WorkspaceSession.Load(path, new JsonFileStorage(), secrets);
                Assert.True(reloaded.McpEnabled);
                Assert.Equal(43751, reloaded.McpPort);
                using OptionsDialog visible = new(reloaded.ServerSortOrder, reloaded.ConnectedIconColorArgb, reloaded.DisconnectedIconColorArgb,
                    reloaded.UseModernVisualStyles, reloaded.ShowSessionTabs, reloaded, CreateServer(isAvailable: true));
                Assert.Contains("MCP", Tabs(visible));
                using McpServerOptionsPage availablePage = new(reloaded, CreateServer(isAvailable: true));
                TableLayoutPanel availableFields = Assert.IsType<TableLayoutPanel>(Assert.Single(availablePage.Controls.Cast<Control>()));
                CheckBox availableEnabled = Assert.IsType<CheckBox>(availableFields.GetControlFromPosition(1, 0));
                Assert.True(availableEnabled.Checked);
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

    [Fact]
    public async Task AccessTabsFollowAvailabilityAndHiddenOverridesSurviveEdits()
    {
        TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Thread thread = new(() =>
        {
            string root = Path.Combine(Path.GetTempPath(), $"YACManMcpTabs-{Guid.NewGuid():N}");
            string statePath = Path.Combine(root, "state.json");
            string filePath = Path.Combine(root, "connections.yacman");
            try
            {
                Directory.CreateDirectory(root);
                using SecretStore secrets = new([]);
                JsonFileStorage storage = new();
                McpAccessSettings policy = new(true, [McpToolIds.ReadFile]);
                ConnectionEntry entry = new(Guid.NewGuid(), "Server", ConnectionType.Ssh, "host", new([policy]));
                ConnectionGroup group = new(Guid.NewGuid(), "Group", [entry], new([policy]));
                ConnectionDocument document = new(Guid.NewGuid(), "File", [group], new([policy]));
                storage.SaveConnection(filePath, new(document, []));
                WorkspaceSession workspace = WorkspaceSession.Load(statePath, storage, secrets);
                workspace.Open(filePath);
                ProfileEditingService service = new(workspace, secrets, _ => { });
                using FileEditDialog hiddenFile = new(service, document, false);
                using GroupEditDialog hiddenGroup = new(service, document.Id, false, group);
                using ConnectionEditDialog hiddenEntry = new(service, document.Id, group.Id, false, entry);
                using FileEditDialog visibleFile = new(service, document, true);
                using GroupEditDialog visibleGroup = new(service, document.Id, true, group);
                using ConnectionEditDialog visibleEntry = new(service, document.Id, group.Id, true, entry);
                foreach (Form dialog in new Form[] { hiddenFile, hiddenGroup, hiddenEntry })
                {
                    Assert.DoesNotContain("MCP access", Tabs(dialog));
                    dialog.GetType().GetMethod("Confirm_Click", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(dialog, [null, EventArgs.Empty]);
                    Assert.Equal(DialogResult.OK, dialog.DialogResult);
                }
                foreach (Form dialog in new Form[] { visibleFile, visibleGroup, visibleEntry })
                {
                    Assert.Contains("MCP access", Tabs(dialog));
                    TableLayoutPanel outer = Assert.IsType<TableLayoutPanel>(Assert.Single(dialog.Controls.Cast<Control>()));
                    TabControl tabs = Assert.IsType<TabControl>(outer.GetControlFromPosition(0, 1));
                    tabs.SelectedTab = tabs.TabPages.Cast<TabPage>().Single(tab => tab.Text == "MCP access");
                    McpAccessSettingsEditor editor = Assert.IsType<McpAccessSettingsEditor>(Assert.Single(tabs.SelectedTab.Controls.Cast<Control>()));
                    TableLayoutPanel fields = Assert.IsType<TableLayoutPanel>(Assert.Single(editor.Controls.Cast<Control>()));
                    Label guidance = Assert.IsType<Label>(fields.GetControlFromPosition(1, 5));
                    Control tools = Assert.IsType<CheckedListBox>(fields.GetControlFromPosition(1, 4));
                    dialog.Show();
                    Application.DoEvents();
                    int previousWidth = 0;
                    foreach (int width in new[] { 1050, 620, 770, 1050 })
                    {
                        dialog.ClientSize = new Size(width, 650);
                        dialog.PerformLayout();
                        tabs.PerformLayout();
                        tabs.SelectedTab.PerformLayout();
                        editor.PerformLayout();
                        fields.PerformLayout();
                        int columnWidth = fields.GetColumnWidths()[1];
                        if (width == 620)
                        {
                            Assert.True(columnWidth < previousWidth);
                        }
                        if (width == 1050)
                        {
                            Assert.True(columnWidth > 420);
                        }
                        Assert.Equal(columnWidth - guidance.Margin.Horizontal, guidance.Width);
                        Assert.True(guidance.Right <= fields.ClientSize.Width);
                        Assert.True(guidance.Height >= guidance.GetPreferredSize(new Size(guidance.Width, 0)).Height);
                        Assert.True(tools.Bottom <= guidance.Top);
                        previousWidth = columnWidth;
                    }
                    dialog.Hide();
                }
                Assert.Same(policy, hiddenFile.ResultOverrides.GetSection<McpAccessSettings>());
                Assert.Same(policy, hiddenGroup.ResultOverrides.GetSection<McpAccessSettings>());
                Assert.Same(policy, hiddenEntry.ResultOverrides.GetSection<McpAccessSettings>());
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

    private static string[] Tabs(Form dialog)
    {
        TableLayoutPanel layout = Assert.IsType<TableLayoutPanel>(Assert.Single(dialog.Controls.Cast<Control>()));
        TabControl tabs = Assert.IsType<TabControl>(layout.GetControlFromPosition(0, 1));
        return [.. tabs.TabPages.Cast<TabPage>().Select(page => page.Text)];
    }

    private static McpServerService CreateServer(bool isAvailable)
    {
        McpApproval approval = new(_ => Task.FromResult(McpApprovalMode.NoApproval));
        McpPowerShellRunner powerShell = new(null!, approval);
        McpFileRunner files = new(null!, powerShell, null!, approval);
        return new(new McpConnectionTreeTool(_ => Task.FromResult(new McpConnectionTree([])), approval),
            new McpEventLogTools(powerShell), new McpFileTools(files), new McpCommandTools(null!, null!, null!, approval),
            (_, _) => Task.FromResult(false), isAvailable);
    }
}
