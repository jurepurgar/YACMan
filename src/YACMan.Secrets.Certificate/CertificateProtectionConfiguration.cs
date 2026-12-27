using YACMan.Abstractions.Secrets;

namespace YACMan.Secrets.Certificate;

public sealed record CertificateProtectionConfiguration
{
    public CertificateProtectionConfiguration(string thumbprint)
    {
        if (string.IsNullOrWhiteSpace(thumbprint))
        {
            throw new SecretProtectionException("A certificate thumbprint configuration is required.");
        }

        Thumbprint = thumbprint;
    }

    public string Thumbprint { get; }
}
