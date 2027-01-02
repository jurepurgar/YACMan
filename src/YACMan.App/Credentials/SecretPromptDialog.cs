using System.Security.Cryptography;
using System.Text;
using YACMan.Core.Secrets;

namespace YACMan.App.Credentials;

internal sealed class SecretPromptDialog : Form
{
    private readonly TextBox password = new() { UseSystemPasswordChar = true, Dock = DockStyle.Fill };
    private readonly System.Windows.Forms.Timer cancellationTimer = new() { Interval = 500 };
    private readonly CancellationToken cancellationToken;

    public SecretPromptDialog(SecretPrompt prompt, CancellationToken cancellationToken)
    {
        this.cancellationToken = cancellationToken;
        bool gatewayToken = prompt.Secret.Kind == SecretKind.GatewayToken;
        bool keyPassphrase = prompt.Secret.Kind == SecretKind.SshKeyFile;
        string secretName = gatewayToken ? "access token" : keyPassphrase ? "SSH key passphrase" : "password";
        Text = gatewayToken ? "Gateway access token required" : keyPassphrase ? "SSH key passphrase required" : "Password required";
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.Font;
        MinimumSize = new Size(420, 200);
        ClientSize = new Size(500, 220);
        string reason = prompt.Reason switch
        {
            SecretPromptReason.NotSaved => $"The {secretName} was not saved.",
            SecretPromptReason.ProviderUnavailable => prompt.Detail ?? $"The {secretName} provider is unavailable.",
            SecretPromptReason.DecryptionFailed => $"The saved {secretName} could not be decrypted.\n{prompt.Detail}",
            _ => throw new ArgumentOutOfRangeException(nameof(prompt))
        };
        string account = string.IsNullOrEmpty(prompt.Secret.Domain) ? prompt.Secret.Username ?? ""
            : $"{prompt.Secret.Domain}\\{prompt.Secret.Username}";
        TableLayoutPanel layout = new() { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 2, RowCount = 4 };
        layout.ColumnStyles.Add(new(SizeType.AutoSize));
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        Label info = new() { Text = reason, AutoSize = true, Dock = DockStyle.Fill };
        layout.Controls.Add(info, 0, 0);
        layout.SetColumnSpan(info, 2);
        layout.Controls.Add(new Label { Text = gatewayToken ? "Profile:" : keyPassphrase ? "Key file:" : "Account:", AutoSize = true }, 0, 1);
        layout.Controls.Add(new Label { Text = gatewayToken ? prompt.Secret.Name : keyPassphrase ? prompt.Secret.PrivateKeyPath : account, AutoSize = true }, 1, 1);
        layout.Controls.Add(new Label { Text = gatewayToken ? "Access &token:" : keyPassphrase ? "&Passphrase:" : "&Password:", AutoSize = true }, 0, 2);
        layout.Controls.Add(password, 1, 2);
        FlowLayoutPanel buttons = new() { AutoSize = true, Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft };
        Button cancel = new() { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        Button ok = new() { Text = "OK", AutoSize = true, DialogResult = DialogResult.OK };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);
        layout.Controls.Add(buttons, 0, 3);
        layout.SetColumnSpan(buttons, 2);
        Controls.Add(layout);
        AcceptButton = ok;
        CancelButton = cancel;
        ActiveControl = password;
        cancellationTimer.Tick += CancellationTimer_Tick;
        cancellationTimer.Start();
    }

    public SecretValue TakePassword()
    {
        byte[] bytes = Encoding.UTF8.GetBytes(password.Text);
        try { return new SecretValue(bytes); }
        finally { CryptographicOperations.ZeroMemory(bytes); password.Clear(); }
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
            password.Clear();
        }

        base.Dispose(disposing);
    }
}
