using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security;
using System.Text.Json;
using YACMan.Core.ConnectionSettings.Mcp;
using YACMan.Core.Storage;

namespace YACMan.App.Mcp;

internal sealed class McpServerOptionsPage : UserControl
{
    private readonly WorkspaceSession workspace;
    private readonly McpServerService server;
    private readonly Func<string, bool> confirmTool;
    private readonly CheckBox enabled = new() { AutoSize = true, Text = "Enable the MCP server" };
    private readonly NumericUpDown port = new() { Minimum = 0, Maximum = 65535, Width = 110 };
    private readonly ComboBox approvalMode = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly CheckedListBox tools = new() { CheckOnClick = true, Height = 190, AccessibleName = "Globally enabled MCP tools" };
    private readonly Label approvalDescription = new() { AutoSize = true };
    private readonly TextBox endpoint = new() { ReadOnly = true };
    private readonly TextBox clientId = new() { ReadOnly = true, Text = McpAuthorizationServer.ClientId };
    private readonly Label status = new() { AutoSize = true, MaximumSize = new Size(420, 0) };
    private readonly Button selectFreePort = new() { Text = "Select free port", AutoSize = true };
    private readonly Button retryStart = new() { Text = "Retry start", AutoSize = true, Visible = false };
    private readonly Button copyEndpoint = new() { Text = "Copy", AutoSize = true, AccessibleName = "Copy endpoint" };
    private readonly Button copyClientId = new() { Text = "Copy", AutoSize = true, AccessibleName = "Copy client ID" };
    private bool updating;

    public McpServerOptionsPage(WorkspaceSession workspace, McpServerService server, Func<string, bool>? confirmTool = null)
    {
        this.workspace = workspace;
        this.server = server;
        this.confirmTool = confirmTool ?? (message => MessageBox.Show(this, message, "Enable MCP tool", MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes);
        port.Value = workspace.McpPort;
        approvalMode.Items.AddRange(["Approve every call", "Approve changes", "Approve commands and scripts", "No approval"]);
        approvalMode.SelectedIndexChanged += ApprovalMode_SelectedIndexChanged;
        approvalMode.SelectedIndex = (int)workspace.McpApprovalMode;
        foreach (string toolId in McpToolIds.All)
        {
            tools.Items.Add(toolId, workspace.McpAllowedTools.Contains(toolId, StringComparer.Ordinal));
        }
        tools.ItemCheck += Tools_ItemCheck;
        McpToolTips.Attach(tools, item => (string)item);
        enabled.CheckedChanged += Enabled_CheckedChanged;
        retryStart.Click += RetryStart_Click;
        copyEndpoint.Click += CopyEndpoint_Click;
        copyClientId.Click += CopyClientId_Click;

        TableLayoutPanel fields = DialogLayout.Fields();
        DialogLayout.AddRow(fields, "", enabled);
        FlowLayoutPanel statusRow = new() { AutoSize = true, WrapContents = false };
        statusRow.Controls.Add(status);
        statusRow.Controls.Add(retryStart);
        DialogLayout.AddRow(fields, "Status:", statusRow);
        FlowLayoutPanel portRow = new() { AutoSize = true, WrapContents = false };
        portRow.Controls.Add(port);
        selectFreePort.Click += SelectFreePort_Click;
        portRow.Controls.Add(selectFreePort);
        DialogLayout.AddRow(fields, "Port:", portRow);
        DialogLayout.AddRow(fields, "Running endpoint:", CopyRow(endpoint, copyEndpoint));
        DialogLayout.AddRow(fields, "OAuth client ID:", CopyRow(clientId, copyClientId));
        Label clientDescription = new()
        {
            AutoSize = true,
            UseMnemonic = false,
            Text = $"Configure MCP clients with the endpoint and the OAuth client ID \"{McpAuthorizationServer.ClientId}\"; no secret is needed. " +
                "You approve each connection in YACMan. Access expires after a few hours and when the server stops."
        };
        DialogLayout.AddRow(fields, "", clientDescription);
        DialogLayout.AddRow(fields, "", new Panel { Height = 16 });
        DialogLayout.AddRow(fields, "Tool approval:", approvalMode);
        DialogLayout.AddRow(fields, "", approvalDescription);
        DialogLayout.AddRow(fields, "", new Panel { Height = 16 });
        Label toolsDescription = new()
        {
            AutoSize = true,
            Text = "Enable the tools you want to make available to MCP clients. You can further restrict tools per file, group or server to tailor access for different servers."
        };
        DialogLayout.AddRow(fields, "", toolsDescription);
        DialogLayout.AddRow(fields, "Global tools:", tools);
        Controls.Add(fields);
        Dock = DockStyle.Fill;
        UpdateDisplay();
    }

    public bool IsBusy { get; private set; }

    public async Task<bool> ApplyPendingSettingsAsync()
    {
        if (!server.IsAvailable)
        {
            return true;
        }
        if ((int)port.Value != workspace.McpPort && !await ApplyAsync(workspace.McpEnabled, (int)port.Value))
        {
            return false;
        }
        try
        {
            McpApprovalMode selected = (McpApprovalMode)approvalMode.SelectedIndex;
            string[] selectedTools = [.. tools.CheckedItems.Cast<string>(), .. workspace.McpAllowedTools.Where(id => !McpToolIds.All.Contains(id, StringComparer.Ordinal))];
            if (selected != workspace.McpApprovalMode || !selectedTools.SequenceEqual(workspace.McpAllowedTools, StringComparer.Ordinal))
            {
                workspace.UpdateMcpSettings(workspace.McpEnabled, workspace.McpPort, selected, selectedTools);
            }
            return true;
        }
        catch (Exception ex) when (IsOperationError(ex))
        {
            MessageBox.Show(this, $"MCP tool settings could not be saved.\n\n{ex.Message}",
                "MCP server error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    private void Tools_ItemCheck(object? sender, ItemCheckEventArgs e)
    {
        string tool = (string)tools.Items[e.Index];
        if (tool == McpToolIds.ReadConnectionTree)
        {
            e.NewValue = CheckState.Checked;
            return;
        }
        if (e.NewValue != CheckState.Checked || McpToolIds.ReadOnly.Contains(tool, StringComparer.Ordinal))
        {
            return;
        }
        string warning = tool == McpToolIds.RunCommand
            ? "This tool can run commands that can do almost anything on a remote server. Enable command approval and review every agent-generated command before allowing it to run."
            : "This tool can change or replace local or remote files and may cause damage.";
        warning += "\n\nYACMan is not responsible for harm caused by an agent. Do you understand and agree to enable this tool?";
        if (!confirmTool(warning))
        {
            e.NewValue = e.CurrentValue;
        }
    }

    private void ApprovalMode_SelectedIndexChanged(object? sender, EventArgs e)
    {
        approvalDescription.Text = (McpApprovalMode)approvalMode.SelectedIndex switch
        {
            McpApprovalMode.ApproveEveryCall => "Ask for approval for every tool call, including connection tree discovery.",
            McpApprovalMode.ApproveChanges => "Ask for approval for tools that are not marked read-only. Read-only calls can still expose sensitive data.",
            McpApprovalMode.ApproveCommandsAndScripts => "Ask for approval for run_command. Other tools may change data without approval, including replacing local files or remote files.",
            McpApprovalMode.NoApproval => "Do not ask for approval for tool calls. Tools can access sensitive data and make changes, including replacing local files or remote files.",
            _ => throw new InvalidOperationException("Select a tool approval mode.")
        };
    }

    private async void Enabled_CheckedChanged(object? sender, EventArgs e)
    {
        if (!updating)
        {
            await ApplyAsync(enabled.Checked, (int)port.Value);
        }
    }

    private async void RetryStart_Click(object? sender, EventArgs e)
    {
        await ApplyAsync(true, (int)port.Value);
    }

    private void SelectFreePort_Click(object? sender, EventArgs e)
    {
        try
        {
            port.Value = McpServerService.SelectFreePort();
        }
        catch (SocketException ex)
        {
            MessageBox.Show(this, $"A free port could not be selected.\n\n{ex.Message}",
                "MCP server error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static TableLayoutPanel CopyRow(TextBox text, Button copy)
    {
        TableLayoutPanel row = new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, Margin = Padding.Empty };
        row.ColumnStyles.Add(new(SizeType.Percent, 100));
        row.ColumnStyles.Add(new(SizeType.AutoSize));
        text.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        row.Controls.Add(text, 0, 0);
        row.Controls.Add(copy, 1, 0);
        return row;
    }

    private void CopyEndpoint_Click(object? sender, EventArgs e) => CopyToClipboard(endpoint.Text, "endpoint");

    private void CopyClientId_Click(object? sender, EventArgs e) => CopyToClipboard(clientId.Text, "client ID");

    private void CopyToClipboard(string value, string description)
    {
        try
        {
            Clipboard.SetText(value);
        }
        catch (ExternalException ex)
        {
            MessageBox.Show(this, $"The {description} could not be copied to the clipboard.\n\n{ex.Message}",
                "MCP server error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private async Task<bool> ApplyAsync(bool shouldEnable, int requestedPort)
    {
        IsBusy = true;
        Enabled = false;
        bool started = false;
        bool saved = false;
        try
        {
            int selectedPort = shouldEnable && requestedPort == 0 ? McpServerService.SelectFreePort() : requestedPort;
            if (!shouldEnable)
            {
                workspace.UpdateMcpSettings(false, selectedPort);
                saved = true;
                await server.StopAsync();
            }
            else
            {
                if (!server.IsRunning || server.Port != selectedPort)
                {
                    await server.StopAsync();
                    await server.StartAsync(selectedPort);
                    started = true;
                }
                workspace.UpdateMcpSettings(true, selectedPort);
                saved = true;
            }
            port.Value = selectedPort;
            return true;
        }
        catch (Exception ex) when (IsOperationError(ex))
        {
            if (started && !saved)
            {
                try
                {
                    await server.StopAsync();
                }
                catch (Exception stopError) when (IsOperationError(stopError))
                {
                    ex = new AggregateException(ex, stopError);
                }
            }
            MessageBox.Show(this, $"MCP server settings could not be applied.\n\n{ex.Message}",
                "MCP server error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
        finally
        {
            Enabled = true;
            IsBusy = false;
            UpdateDisplay();
        }
    }

    private void UpdateDisplay()
    {
        updating = true;
        try
        {
            enabled.Checked = server.IsAvailable && workspace.McpEnabled;
        }
        finally
        {
            updating = false;
        }
        enabled.Enabled = server.IsAvailable;
        status.Text = server.IsRunning ? "Running" : server.IsAvailable && workspace.McpEnabled ? "Stopped - unable to start" : "Stopped";
        port.Enabled = server.IsAvailable && !server.IsRunning;
        selectFreePort.Enabled = server.IsAvailable && !server.IsRunning;
        approvalMode.Enabled = server.IsAvailable;
        copyClientId.Enabled = server.IsAvailable;
        retryStart.Visible = server.IsAvailable && workspace.McpEnabled && !server.IsRunning;
        endpoint.Text = server.IsRunning ? server.Endpoint : string.Empty;
        copyEndpoint.Enabled = server.IsRunning;
    }

    private static bool IsOperationError(Exception ex) => ex is IOException or SocketException or UnauthorizedAccessException
        or InvalidOperationException or ArgumentException or NotSupportedException or SecurityException or JsonException;
}
