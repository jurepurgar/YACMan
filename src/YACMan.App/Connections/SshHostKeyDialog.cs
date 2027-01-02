using YACMan.Core.ConnectionSettings.Ssh;

namespace YACMan.App.Connections;

internal sealed class SshHostKeyDialog : Form
{
    private readonly System.Windows.Forms.Timer cancellationTimer = new() { Interval = 500 };
    private readonly CancellationToken cancellationToken;

    public SshHostKeyDialog(SshHostKey presented, SshHostKeyDecision decision, CancellationToken cancellationToken = default)
    {
        this.cancellationToken = cancellationToken;
        bool changed = decision.Status == SshHostKeyStatus.Changed;
        Text = changed ? "SSH host key changed" : "Trust SSH host key";
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.Font;
        ClientSize = new Size(680, 370);
        MinimumSize = new Size(600, 330);

        string warning = changed
            ? "WARNING: The server presented a different host key. This may indicate an interception or a server change. The connection was stopped."
            : "This server is not yet trusted. Verify the fingerprint through a separate trusted channel before accepting it.";
        string existing = decision.TrustedKey is null ? "" : $"\r\nPreviously trusted: {decision.TrustedKey.Fingerprint}\r\nStored in: {ScopeName(decision.Scope!.Value)}";
        TextBox details = new()
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            Text = $"{warning}\r\n\r\nHost: {presented.Host}\r\nPort: {presented.Port}\r\nKey type: {presented.Algorithm}\r\nFingerprint: {presented.Fingerprint}{existing}\r\n\r\nSaving trust will require reconnecting."
        };
        FlowLayoutPanel buttons = new() { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 8, 0, 0) };
        Button cancel = new() { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        buttons.Controls.Add(cancel);
        if (!changed || decision.Scope == SshHostKeyScope.ConnectionFile)
        {
            Button file = new() { Text = changed ? "Replace file key" : "Trust in connection file", AutoSize = true };
            file.Click += (_, _) => Accept(SshHostKeyScope.ConnectionFile);
            buttons.Controls.Add(file);
        }
        if (!changed || decision.Scope == SshHostKeyScope.Application)
        {
            Button application = new() { Text = changed ? "Replace application key" : "Trust in application", AutoSize = true };
            application.Click += (_, _) => Accept(SshHostKeyScope.Application);
            buttons.Controls.Add(application);
        }
        Panel layout = new() { Dock = DockStyle.Fill, Padding = new Padding(12) };
        layout.Controls.Add(details);
        layout.Controls.Add(buttons);
        Controls.Add(layout);
        CancelButton = cancel;
        cancellationTimer.Tick += CancellationTimer_Tick;
        cancellationTimer.Start();
    }

    public SshHostKeyScope? SelectedScope { get; private set; }

    private void Accept(SshHostKeyScope scope)
    {
        SelectedScope = scope;
        DialogResult = DialogResult.OK;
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

    private static string ScopeName(SshHostKeyScope scope) => scope switch
    {
        SshHostKeyScope.ConnectionFile => "connection file",
        SshHostKeyScope.Application => "application storage",
        _ => throw new ArgumentOutOfRangeException(nameof(scope))
    };
}
