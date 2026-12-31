namespace YACMan.App.Mcp;

internal sealed class McpClientApprovalDialog : Form
{
    private readonly System.Windows.Forms.Timer cancellationTimer = new() { Interval = 500 };
    private readonly CancellationToken cancellationToken;

    public McpClientApprovalDialog(McpAuthorizationRequest request, CancellationToken cancellationToken)
    {
        this.cancellationToken = cancellationToken;
        Text = "MCP client connection request";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = false;
        MaximizeBox = false;
        TopMost = true;
        AutoScaleDimensions = new SizeF(7F, 15F);
        AutoScaleMode = AutoScaleMode.Font;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        TableLayoutPanel layout = new() { AutoSize = true, ColumnCount = 1, Padding = new Padding(12) };
        layout.Controls.Add(new Label
        {
            AutoSize = true,
            MaximumSize = new Size(460, 0),
            Text = "An application on this computer is asking to connect to the YACMan MCP server. " +
                "Allow it only if you just started the connection and the code matches the one in your browser."
        });
        layout.Controls.Add(new Label
        {
            AutoSize = true,
            Margin = new Padding(3, 12, 3, 12),
            Text = $"Verification code: {request.VerificationCode}"
        });
        layout.Controls.Add(new Label
        {
            AutoSize = true,
            MaximumSize = new Size(460, 0),
            UseMnemonic = false,
            Text = $"Client ID: {McpAuthorizationServer.ClientId}\nRedirect address: {request.RedirectUri}\n" +
                $"Access expires after {McpAuthorizationServer.TokenLifetime.TotalHours:0} hours."
        });
        FlowLayoutPanel buttons = new() { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        Button deny = new() { Text = "&Deny", AutoSize = true, DialogResult = DialogResult.Cancel };
        Button allow = new() { Text = "&Allow", AutoSize = true, DialogResult = DialogResult.OK };
        buttons.Controls.Add(deny);
        buttons.Controls.Add(allow);
        layout.Controls.Add(buttons);
        Controls.Add(layout);
        // Deny is the default: the dialog can appear while the user is typing.
        AcceptButton = deny;
        CancelButton = deny;
        ActiveControl = deny;

        cancellationTimer.Tick += CancellationTimer_Tick;
        cancellationTimer.Start();
    }

    private void CancellationTimer_Tick(object? sender, EventArgs e)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            cancellationTimer.Stop();
            DialogResult = DialogResult.Cancel;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            cancellationTimer.Dispose();
        }

        base.Dispose(disposing);
    }
}
