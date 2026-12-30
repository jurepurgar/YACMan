using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security;
using System.Text.Json;
using YACMan.Core.Storage;

namespace YACMan.App.Mcp;

internal sealed class McpServerOptionsPage : UserControl
{
    private readonly WorkspaceSession workspace;
    private readonly McpServerService server;
    private readonly CheckBox enabled = new() { AutoSize = true, Text = "Enable the MCP server" };
    private readonly NumericUpDown port = new() { Minimum = 0, Maximum = 65535, Width = 110 };
    private readonly ComboBox approvalMode = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly Label approvalDescription = new() { AutoSize = true, MaximumSize = new Size(420, 0) };
    private readonly TextBox endpoint = new() { ReadOnly = true };
    private readonly TextBox token = new() { ReadOnly = true };
    private readonly Label status = new() { AutoSize = true };
    private readonly Button selectFreePort = new() { Text = "Select free port", AutoSize = true };
    private readonly Button retryStart = new() { Text = "Retry start", AutoSize = true, Visible = false };
    private readonly Button copyToken = new() { Text = "Copy token", AutoSize = true };
    private readonly Button regenerateToken = new() { Text = "Generate new token", AutoSize = true };
    private bool updating;

    public McpServerOptionsPage(WorkspaceSession workspace, McpServerService server)
    {
        this.workspace = workspace;
        this.server = server;
        port.Value = workspace.McpPort;
        approvalMode.Items.AddRange(["Approve every call", "Approve changes", "Approve commands and scripts", "No approval"]);
        approvalMode.SelectedIndexChanged += ApprovalMode_SelectedIndexChanged;
        approvalMode.SelectedIndex = (int)workspace.McpApprovalMode;
        enabled.CheckedChanged += Enabled_CheckedChanged;
        retryStart.Click += RetryStart_Click;
        copyToken.Click += CopyToken_Click;
        regenerateToken.Click += RegenerateToken_Click;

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
        DialogLayout.AddRow(fields, "Running endpoint:", endpoint);
        DialogLayout.AddRow(fields, "Tool approval:", approvalMode);
        DialogLayout.AddRow(fields, "", approvalDescription);
        DialogLayout.AddRow(fields, "Temporary bearer token:", token);
        FlowLayoutPanel tokenButtons = new() { AutoSize = true, WrapContents = false };
        tokenButtons.Controls.Add(copyToken);
        tokenButtons.Controls.Add(regenerateToken);
        DialogLayout.AddRow(fields, "", tokenButtons);
        DialogLayout.AddRow(fields, "", new Label
        {
            AutoSize = true,
            MaximumSize = new Size(420, 0),
            Text = "Stop the server to change its port. The port is saved when you enable the server or click OK. Enabling, disabling and generating a token take effect immediately, even if Options is cancelled."
        });
        Controls.Add(fields);
        Dock = DockStyle.Fill;
        UpdateDisplay();
    }

    public bool IsBusy { get; private set; }

    public async Task<bool> ApplyPendingSettingsAsync()
    {
        if ((int)port.Value != workspace.McpPort && !await ApplyAsync(workspace.McpEnabled, (int)port.Value, regenerate: false))
        {
            return false;
        }
        try
        {
            McpApprovalMode selected = (McpApprovalMode)approvalMode.SelectedIndex;
            if (selected != workspace.McpApprovalMode)
            {
                workspace.UpdateMcpSettings(workspace.McpEnabled, workspace.McpPort, selected);
            }
            return true;
        }
        catch (Exception ex) when (IsOperationError(ex))
        {
            MessageBox.Show(this, $"MCP approval settings could not be saved.\n\n{ex.Message}",
                "MCP server error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    private void ApprovalMode_SelectedIndexChanged(object? sender, EventArgs e)
    {
        approvalDescription.Text = (McpApprovalMode)approvalMode.SelectedIndex switch
        {
            McpApprovalMode.ApproveEveryCall => "Ask for approval for every tool call, including connection tree discovery.",
            McpApprovalMode.ApproveChanges => "Ask for approval for tools that are not marked read-only. Read-only calls can still expose sensitive data.",
            McpApprovalMode.ApproveCommandsAndScripts => "Ask for approval for commands, scripts and unclassified tools. Other tools may change data without approval, including replacing local files.",
            McpApprovalMode.NoApproval => "Do not ask for approval for tool calls. Tools can access sensitive data and make changes, including replacing local files.",
            _ => throw new InvalidOperationException("Select a tool approval mode.")
        };
    }

    private async void Enabled_CheckedChanged(object? sender, EventArgs e)
    {
        if (!updating)
        {
            await ApplyAsync(enabled.Checked, (int)port.Value, regenerate: false);
        }
    }

    private async void RetryStart_Click(object? sender, EventArgs e)
    {
        await ApplyAsync(true, (int)port.Value, regenerate: false);
    }

    private async void RegenerateToken_Click(object? sender, EventArgs e)
    {
        await ApplyAsync(true, server.Port, regenerate: true);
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

    private void CopyToken_Click(object? sender, EventArgs e)
    {
        if (server.Token is not { } currentToken)
        {
            return;
        }
        try
        {
            Clipboard.SetText(currentToken);
        }
        catch (ExternalException ex)
        {
            MessageBox.Show(this, $"The token could not be copied to the clipboard.\n\n{ex.Message}",
                "MCP server error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private async Task<bool> ApplyAsync(bool shouldEnable, int requestedPort, bool regenerate)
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
                if (!server.IsRunning || server.Port != selectedPort || regenerate)
                {
                    await server.StopAsync();
                    await server.StartAsync(selectedPort);
                    started = true;
                }
                workspace.UpdateMcpSettings(true, selectedPort);
                saved = true;
            }
            if (!regenerate)
            {
                port.Value = selectedPort;
            }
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
            enabled.Checked = workspace.McpEnabled;
        }
        finally
        {
            updating = false;
        }
        status.Text = server.IsRunning ? "Running" : workspace.McpEnabled ? "Stopped - unable to start" : "Stopped";
        port.Enabled = !server.IsRunning;
        selectFreePort.Enabled = !server.IsRunning;
        retryStart.Visible = workspace.McpEnabled && !server.IsRunning;
        endpoint.Text = server.IsRunning ? server.Endpoint : string.Empty;
        token.Text = server.Token ?? string.Empty;
        copyToken.Enabled = server.Token is not null;
        regenerateToken.Enabled = server.IsRunning;
    }

    private static bool IsOperationError(Exception ex) => ex is IOException or SocketException or UnauthorizedAccessException
        or InvalidOperationException or ArgumentException or NotSupportedException or SecurityException or JsonException;
}
