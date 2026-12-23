using System.Security.Cryptography;
using System.Text;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;

namespace YACMan.App.Credentials;

internal sealed class ConnectAsDialog : Form
{
    private sealed record Choice(string Text, ProfileReference? Reference)
    {
        public override string ToString() => Text;
    }

    private readonly ComboBox choices = new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox username = new() { Dock = DockStyle.Fill };
    private readonly TextBox domain = new() { Dock = DockStyle.Fill };
    private readonly TextBox password = new() { Dock = DockStyle.Fill, UseSystemPasswordChar = true };

    public ConnectAsDialog(ConnectionWorkspace workspace, Guid fileId, SecretStore secrets, bool allowSshPrivateKey)
    {
        Text = "Connect as";
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.Font;
        MinimumSize = new Size(420, 230);
        ClientSize = new Size(500, 250);

        choices.Items.Add(new Choice("Custom credentials", null));
        ConnectionDocument file = workspace.Files.First(item => item.Id == fileId);
        ProtectedSecret[] snapshot = [.. secrets.Snapshot()];
        void AddProfiles(IEnumerable<CredentialProfile> profiles, Guid? scope, string label)
        {
            foreach (CredentialProfile profile in profiles.OrderBy(item => item.Name))
            {
                CredentialProfileKind kind = CredentialProfileKindResolver.GetKind(profile, scope, snapshot);
                if (kind is CredentialProfileKind.UsernamePassword or CredentialProfileKind.Laps ||
                    (allowSshPrivateKey && kind == CredentialProfileKind.SshKeyFile))
                {
                    choices.Items.Add(new Choice($"{profile.Name} ({label})", new(profile.Id, scope)));
                }
            }
        }
        AddProfiles(file.Profiles, fileId, "connection file");
        AddProfiles(workspace.GlobalProfiles, null, "global");
        choices.SelectedIndex = 0;

        TableLayoutPanel layout = new() { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 2, RowCount = 5 };
        layout.ColumnStyles.Add(new(SizeType.AutoSize));
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        for (int i = 0; i < 4; i++)
        {
            layout.RowStyles.Add(new(SizeType.AutoSize));
        }
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.Controls.Add(new Label { Text = "&Credentials:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        layout.Controls.Add(choices, 1, 0);
        layout.Controls.Add(new Label { Text = "&Username:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
        layout.Controls.Add(username, 1, 1);
        layout.Controls.Add(new Label { Text = "&Domain:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 2);
        layout.Controls.Add(domain, 1, 2);
        layout.Controls.Add(new Label { Text = "&Password:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 3);
        layout.Controls.Add(password, 1, 3);
        FlowLayoutPanel buttons = new() { AutoSize = true, Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft };
        Button cancel = new() { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        Button ok = new() { Text = "OK", AutoSize = true };
        ok.Click += (_, _) =>
        {
            if (SelectedProfile is null && string.IsNullOrWhiteSpace(username.Text))
            {
                MessageBox.Show(this, "Enter a username.", "Connect as", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                username.Focus();
                return;
            }
            DialogResult = DialogResult.OK;
        };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);
        layout.Controls.Add(buttons, 0, 4);
        layout.SetColumnSpan(buttons, 2);
        Controls.Add(layout);
        AcceptButton = ok;
        CancelButton = cancel;
        choices.SelectedIndexChanged += (_, _) =>
        {
            bool custom = SelectedProfile is null;
            username.Enabled = domain.Enabled = password.Enabled = custom;
            if (!custom)
            {
                password.Clear();
            }
        };
    }

    public ProfileReference? SelectedProfile => (choices.SelectedItem as Choice)?.Reference;

    public ResolvedCredentials TakeCredentials()
    {
        byte[] bytes = Encoding.UTF8.GetBytes(password.Text);
        try
        {
            return new(username.Text.Trim(), domain.Text.Trim(), new SecretValue(bytes));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
            password.Clear();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            password.Clear();
        }
        base.Dispose(disposing);
    }
}
