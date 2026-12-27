using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using YACMan.Abstractions.Secrets;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;
using YACMan.Core.Storage;
using YACMan.Secrets.Certificate;
using Xunit;

namespace YACMan.Core.Tests;

public sealed class CertificateSecretProtectorTests
{
    [Fact]
    public void ProtectRejectsMissingAndWrongConfiguration()
    {
        using CertificateFixture fixture = new();
        CertificateSecretProtector protector = fixture.CreateProtector();

        Assert.Equal(typeof(CertificateProtectionConfiguration), protector.ConfigurationType);
        SecretProtectionException exception = Assert.Throws<SecretProtectionException>(() => protector.Protect<CertificateProtectionConfiguration?>([1, 2, 3], null));
        Assert.Throws<SecretProtectionException>(() => protector.Protect([1, 2, 3], EmptySecretProtectionConfiguration.Instance));
        Assert.Throws<SecretProtectionException>(() => protector.Unprotect<CertificateProtectionConfiguration?>([1, 2, 3], null));
        Assert.Throws<SecretProtectionException>(() => protector.Unprotect([1, 2, 3], EmptySecretProtectionConfiguration.Instance));
        Assert.Throws<SecretProtectionException>(() => protector.Protect([1], new CertificateProtectionConfiguration("invalid")));
        Assert.Throws<SecretProtectionException>(() => protector.Unprotect([1], new CertificateProtectionConfiguration("invalid")));
        Assert.Contains("configuration", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LongSecretRoundTripsWithoutStoringCertificateIdentifier()
    {
        using CertificateFixture fixture = new();
        CertificateSecretProtector protector = fixture.CreateProtector();
        byte[] plaintext = RandomNumberGenerator.GetBytes(256 * 1024);
        try
        {
            CertificateProtectionConfiguration configuration = new(fixture.Thumbprint);
            byte[] encrypted = protector.Protect(plaintext, configuration);
            int wrappedKeyLength = (encrypted[10] << 8) | encrypted[11];
            Assert.Equal(256, wrappedKeyLength);
            Assert.Equal(8 + 1 + 1 + 2 + wrappedKeyLength + 12 + 4 + plaintext.Length + 16, encrypted.Length);
            Assert.Equal(-1, encrypted.AsSpan().IndexOf(Encoding.ASCII.GetBytes(fixture.Thumbprint)));
            Assert.Equal(-1, encrypted.AsSpan().IndexOf(Convert.FromHexString(fixture.Thumbprint)));

            byte[] decrypted = protector.Unprotect(encrypted, configuration);
            try
            {
                Assert.Equal(plaintext, decrypted);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(decrypted);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    [Fact]
    public void ProtectUsesFreshKeyAndNonceForEveryEnvelope()
    {
        using CertificateFixture fixture = new();
        CertificateSecretProtector protector = fixture.CreateProtector();
        byte[] plaintext = [4, 8, 15, 16, 23, 42];

        CertificateProtectionConfiguration configuration = new(fixture.Thumbprint);
        byte[] first = protector.Protect(plaintext, configuration);
        byte[] second = protector.Protect(plaintext, configuration);

        Assert.NotEqual(first, second);
        Assert.Equal(plaintext, protector.Unprotect(first, configuration));
        Assert.Equal(plaintext, protector.Unprotect(second, configuration));
    }

    [Fact]
    public void ExpiredCertificateStillDecryptsPreviouslyProtectedSecret()
    {
        using CertificateFixture fixture = new(expired: true);
        CertificateSecretProtector protector = fixture.CreateProtector();
        CertificateProtectionConfiguration configuration = new(fixture.Thumbprint);
        byte[] encrypted = protector.Protect([2, 7, 1, 8], configuration);

        Assert.Equal(new byte[] { 2, 7, 1, 8 }, protector.Unprotect(encrypted, configuration));
    }

    [Fact]
    public void UnprotectRejectsTamperedMetadataCiphertextAndTag()
    {
        using CertificateFixture fixture = new();
        CertificateSecretProtector protector = fixture.CreateProtector();
        CertificateProtectionConfiguration configuration = new(fixture.Thumbprint);
        byte[] encrypted = protector.Protect([11, 12, 13, 14], configuration);
        int wrappedKeyLengthOffset = 10;
        int wrappedKeyLength = (encrypted[wrappedKeyLengthOffset] << 8) | encrypted[wrappedKeyLengthOffset + 1];
        int wrappedKeyOffset = wrappedKeyLengthOffset + 2;
        int nonceOffset = wrappedKeyOffset + wrappedKeyLength;
        int ciphertextLengthOffset = nonceOffset + 12;
        int ciphertextOffset = ciphertextLengthOffset + sizeof(uint);

        foreach (int index in new[] { 0, 8, 9, wrappedKeyLengthOffset, wrappedKeyOffset, nonceOffset, ciphertextLengthOffset, ciphertextOffset, encrypted.Length - 1 })
        {
            byte[] tampered = (byte[])encrypted.Clone();
            tampered[index] ^= 0x01;
            Assert.Throws<SecretProtectionException>(() => protector.Unprotect(tampered, configuration));
        }
    }

    [Fact]
    public void MissingOrMismatchedCertificateFailsExplicitly()
    {
        using CertificateFixture fixture = new();
        using CertificateFixture otherFixture = new();
        CertificateSecretProtector protector = fixture.CreateProtector();
        CertificateProtectionConfiguration configuration = new(fixture.Thumbprint);
        CertificateProtectionConfiguration otherConfiguration = new(otherFixture.Thumbprint);
        byte[] encrypted = protector.Protect([1, 3, 5], configuration);
        CertificateSecretProtector missingCertificate = new(_ => null);
        CertificateSecretProtector wrongCertificate = new(_ => otherFixture.CreateCertificate());

        Assert.Throws<SecretProtectionException>(() => missingCertificate.Unprotect(encrypted, configuration));
        Assert.Throws<SecretProtectionException>(() => wrongCertificate.Unprotect(encrypted, configuration));
        Assert.Throws<SecretProtectionException>(() => otherFixture.CreateProtector().Unprotect(encrypted, otherConfiguration));
        Assert.Throws<SecretProtectionException>(() => missingCertificate.Protect([1], configuration));
    }

    [Fact]
    public void ValidateConfigurationRequiresWorkingRoundTrip()
    {
        using CertificateFixture fixture = new();
        CertificateProtectionConfiguration configuration = new(fixture.Thumbprint);
        fixture.CreateProtector().ValidateConfiguration(configuration);

        using X509Certificate2 certificate = fixture.CreateCertificate();
        byte[] publicCertificate = certificate.Export(X509ContentType.Cert);
        CertificateSecretProtector publicOnly = new(_ => X509CertificateLoader.LoadCertificate(publicCertificate));
        SecretProtectionException error = Assert.Throws<SecretProtectionException>(() => publicOnly.ValidateConfiguration(configuration));
        Assert.Contains("private key", error.Message, StringComparison.OrdinalIgnoreCase);
        CertificateSecretProtector missing = new(_ => null);
        Assert.Throws<SecretProtectionException>(() => missing.ValidateConfiguration(configuration));

        int resolutions = 0;
        CertificateSecretProtector privateKeyDisappears = new(_ => ++resolutions == 1
            ? fixture.CreateCertificate() : X509CertificateLoader.LoadCertificate(publicCertificate));
        Assert.Throws<SecretProtectionException>(() => privateKeyDisappears.ValidateConfiguration(configuration));
        Assert.Equal(2, resolutions);
    }

    [Fact]
    public void UnprotectReportsKeyDecryptionAndIntegrityFailuresSeparately()
    {
        using CertificateFixture fixture = new();
        using CertificateFixture other = new();
        CertificateSecretProtector protector = fixture.CreateProtector();
        CertificateProtectionConfiguration configuration = new(fixture.Thumbprint);
        byte[] encrypted = protector.Protect([1, 2, 3], configuration);

        SecretProtectionException keyError = Assert.Throws<SecretProtectionException>(() =>
            other.CreateProtector().Unprotect(encrypted, new CertificateProtectionConfiguration(other.Thumbprint)));
        Assert.Contains("private key could not decrypt", keyError.Message);

        encrypted[^1] ^= 1;
        SecretProtectionException integrityError = Assert.Throws<SecretProtectionException>(() => protector.Unprotect(encrypted, configuration));
        Assert.Contains("integrity check failed", integrityError.Message);
    }

    [Fact]
    public void ProtectRejectsCertificateWithoutPrivateKey()
    {
        using CertificateFixture fixture = new();
        using X509Certificate2 certificate = fixture.CreateCertificate();
        byte[] publicCertificate = certificate.Export(X509ContentType.Cert);
        CertificateSecretProtector protector = new(_ => X509CertificateLoader.LoadCertificate(publicCertificate));

        Assert.Throws<SecretProtectionException>(() => protector.Protect([1], new CertificateProtectionConfiguration(fixture.Thumbprint)));
    }

    [Fact]
    public void UnprotectRejectsMalformedEnvelope()
    {
        using CertificateFixture fixture = new();
        CertificateSecretProtector protector = fixture.CreateProtector();
        CertificateProtectionConfiguration configuration = new(fixture.Thumbprint);
        byte[] encrypted = protector.Protect([7], configuration);
        byte[] badVersion = (byte[])encrypted.Clone();
        badVersion[8]++;

        Assert.Throws<SecretProtectionException>(() => protector.Unprotect(encrypted.AsSpan(0, encrypted.Length - 1), configuration));
        Assert.Throws<SecretProtectionException>(() => protector.Unprotect(badVersion.AsSpan(), configuration));
    }

    [Fact]
    public async Task GlobalCertificateChangeReprotectsOpenFileUntilSaved()
    {
        using CertificateFixture oldCertificate = new();
        using CertificateFixture newCertificate = new();
        CertificateSecretProtector protector = new(thumbprint => thumbprint == oldCertificate.Thumbprint
            ? oldCertificate.CreateCertificate() : thumbprint == newCertificate.Thumbprint ? newCertificate.CreateCertificate() : null);
        ProviderConfiguration oldConfiguration = ProviderConfiguration.Create(new CertificateProtectionConfiguration(oldCertificate.Thumbprint));
        ProviderConfiguration newConfiguration = ProviderConfiguration.Create(new CertificateProtectionConfiguration(newCertificate.Thumbprint));
        SettingsOverrides Settings(ProviderConfiguration configuration) => new([new SecretProtectionSettings(
            new Dictionary<string, ProviderConfiguration> { [protector.Id] = configuration })]);
        string directory = Path.Combine(Path.GetTempPath(), "YACManCertificateIntegration-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string app = Path.Combine(directory, "application.json");
            string path = Path.Combine(directory, "connections.yacman");
            Guid fileId = Guid.NewGuid();
            using SecretStore secrets = new([protector], new Protector());
            using SecretValue value = new([7, 8, 9]);
            ProtectedSecret secret = secrets.Protect(new(Guid.NewGuid(), fileId), SecretKind.UsernamePassword, "account", protector.Id, value, configuration: oldConfiguration);
            JsonFileStorage storage = new();
            storage.SaveApplication(app, new(new(Settings(oldConfiguration), [], []), new([])));
            storage.SaveConnection(path, new(new ConnectionDocument(fileId, "File", []), [secret]));
            WorkspaceSession workspace = WorkspaceSession.Load(app, storage, secrets);
            workspace.Open(path);
            workspace.UpdateGlobalSettings(Settings(newConfiguration));
            Assert.True(workspace.IsDirty(fileId));
            ProtectedSecret onDisk = Assert.Single(storage.LoadConnection(path).Secrets);
            Assert.Equal(new byte[] { 7, 8, 9 }, protector.Unprotect(onDisk.GetCiphertext()!, new CertificateProtectionConfiguration(oldCertificate.Thumbprint)));
            using SecretValue? resolved = await secrets.ResolveAsync(secret.Reference, (request, token) => throw new InvalidOperationException("Unexpected prompt"),
                TestContext.Current.CancellationToken, workspace.Workspace.GetSecretProtectionConfiguration(secret));
            Assert.Equal(new byte[] { 7, 8, 9 }, resolved!.Bytes.ToArray());
            workspace.Save(fileId);
            ProtectedSecret saved = Assert.Single(storage.LoadConnection(path).Secrets);
            Assert.Throws<SecretProtectionException>(() => protector.Unprotect(saved.GetCiphertext()!, new CertificateProtectionConfiguration(oldCertificate.Thumbprint)));
            Assert.Equal(new byte[] { 7, 8, 9 }, protector.Unprotect(saved.GetCiphertext()!, new CertificateProtectionConfiguration(newCertificate.Thumbprint)));
            Assert.False(workspace.IsDirty(fileId));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class CertificateFixture : IDisposable
    {
        private readonly byte[] _pfx;
        private readonly string _password;

        public CertificateFixture(bool expired = false)
        {
            _password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
            using RSA rsa = RSA.Create(2048);
            CertificateRequest request = new("CN=YACMan Certificate Protector Test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            DateTimeOffset now = DateTimeOffset.UtcNow;
            DateTimeOffset notBefore = expired ? now.AddYears(-2) : now.AddDays(-1);
            DateTimeOffset notAfter = expired ? now.AddYears(-1) : now.AddDays(1);
            using X509Certificate2 certificate = request.CreateSelfSigned(notBefore, notAfter);
            Thumbprint = certificate.Thumbprint ?? throw new InvalidOperationException("Test certificate has no thumbprint.");
            _pfx = certificate.Export(X509ContentType.Pfx, _password);
        }

        public string Thumbprint { get; }

        public CertificateSecretProtector CreateProtector() => new(_ => CreateCertificate());

        public X509Certificate2 CreateCertificate() =>
            X509CertificateLoader.LoadPkcs12(_pfx, _password, X509KeyStorageFlags.EphemeralKeySet | X509KeyStorageFlags.Exportable);

        public void Dispose() => CryptographicOperations.ZeroMemory(_pfx);
    }
}
