using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using YACMan.Abstractions.Secrets;
using YACMan.Secrets.Certificate;

namespace YACMan.App.Connections;

internal sealed class CertificateProtectionSettingsControl : UserControl
{
    private readonly TextBox configuration = new() { ReadOnly = true };
    private readonly Button select = new() { Text = "Select certificate...", AutoSize = true };
    private readonly Label details = new() { AutoSize = true, MaximumSize = new Size(480, 0) };

    public CertificateProtectionSettingsControl()
    {
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Dock = DockStyle.Top;
        TableLayoutPanel fields = new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, ColumnCount = 2 };
        fields.ColumnStyles.Add(new(SizeType.AutoSize));
        fields.ColumnStyles.Add(new(SizeType.Percent, 100));
        fields.Controls.Add(new Label { Text = "Certificate:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        configuration.Dock = DockStyle.Fill;
        fields.Controls.Add(configuration, 1, 0);
        fields.Controls.Add(select, 1, 1);
        fields.Controls.Add(details, 1, 2);
        Controls.Add(fields);
        select.Click += SelectCertificate;
    }

    public event Action<CertificateProtectionConfiguration>? ConfigurationChanged;

    public void ShowConfiguration(CertificateProtectionConfiguration? value, bool editable)
    {
        select.Enabled = editable;
        configuration.Text = value?.Thumbprint ?? "";
        details.Text = "";
        if (value is not null)
        {
            ShowDetails(value.Thumbprint);
        }
    }

    public void ShowConfigurationError(string error, bool editable)
    {
        select.Enabled = editable;
        configuration.Text = "<unreadable configuration>";
        details.Text = $"Unable to read provider configuration: {error}";
    }

    private void SelectCertificate(object? sender, EventArgs e)
    {
        try
        {
            using X509Store store = new(StoreName.My, StoreLocation.CurrentUser);
            store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
            X509Certificate2Collection certificates = store.Certificates;
            X509Certificate2Collection eligible = new();
            X509Certificate2Collection? selected = null;
            try
            {
                DateTime now = DateTime.Now;
                foreach (X509Certificate2 certificate in certificates)
                {
                    using RSA? rsa = certificate.GetRSAPublicKey();
                    if (rsa is not null && certificate.HasPrivateKey && now >= certificate.NotBefore && now <= certificate.NotAfter)
                    {
                        eligible.Add(certificate);
                    }
                }
                if (eligible.Count == 0)
                {
                    MessageBox.Show(this, "No currently valid RSA certificates with a private key were found in Current User\\Personal.", "Select certificate", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                selected = X509Certificate2UI.SelectFromCollection(eligible, "Select certificate", "Select a certificate used to protect secrets.", X509SelectionFlag.SingleSelection, FindForm()?.Handle ?? IntPtr.Zero);
                if (selected.Count > 0)
                {
                    CertificateProtectionConfiguration chosen = new(selected[0].Thumbprint);
                    new CertificateSecretProtector().ValidateConfiguration(chosen);
                    ConfigurationChanged?.Invoke(chosen);
                }
            }
            finally
            {
                if (selected is not null)
                {
                    foreach (X509Certificate2 certificate in selected)
                    {
                        if (!certificates.Cast<X509Certificate2>().Any(item => ReferenceEquals(item, certificate)))
                        {
                            certificate.Dispose();
                        }
                    }
                }
                foreach (X509Certificate2 certificate in certificates)
                {
                    certificate.Dispose();
                }
            }
        }
        catch (Exception ex) when (ex is SecretProtectionException or CryptographicException or InvalidOperationException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, ex.Message, "Certificate selection failed", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void ShowDetails(string thumbprint)
    {
        try
        {
            using X509Store store = new(StoreName.My, StoreLocation.CurrentUser);
            store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
            X509Certificate2Collection certificates = store.Certificates;
            try
            {
                string normalized = new(thumbprint.Where(Uri.IsHexDigit).Select(char.ToUpperInvariant).ToArray());
                X509Certificate2? certificate = certificates.Cast<X509Certificate2>().FirstOrDefault(item => item.Thumbprint == normalized);
                if (certificate is null)
                {
                    details.Text = "Certificate not found in Current User\\Personal.";
                }
                else
                {
                    using RSA? rsa = certificate.GetRSAPublicKey();
                    bool valid = DateTime.Now >= certificate.NotBefore && DateTime.Now <= certificate.NotAfter;
                    string warning = rsa is null ? "\nThis certificate does not have an RSA key."
                        : !certificate.HasPrivateKey ? "\nThis certificate has no private key."
                        : !valid ? "\nThis certificate is not currently valid." : "";
                    details.Text = $"Subject: {certificate.Subject}\nValid from: {certificate.NotBefore:g}\nValid until: {certificate.NotAfter:g}{warning}";
                }
            }
            finally
            {
                foreach (X509Certificate2 certificate in certificates)
                {
                    certificate.Dispose();
                }
            }
        }
        catch (Exception ex) when (ex is CryptographicException or InvalidOperationException or UnauthorizedAccessException)
        {
            details.Text = $"Unable to inspect certificate: {ex.Message}";
        }
    }
}
