using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using YACMan.Core.ConnectionSettings.Ssh;
using YACMan.Ssh;
using Xunit;

namespace YACMan.Ssh.Tests;

public sealed class SshPrivateKeyTransportTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ValidPrivateKeyIsLoadedBeforeConnecting(bool encrypted)
    {
        using RSA rsa = RSA.Create(2048);
        string key = encrypted
            ? rsa.ExportEncryptedPkcs8PrivateKeyPem("test passphrase", new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 1000))
            : rsa.ExportPkcs8PrivateKeyPem();
        string path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, key, TestContext.Current.CancellationToken);
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
            TcpListener listener = new(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                ReadOnlyMemory<byte>? passphrase = encrypted ? Encoding.UTF8.GetBytes("test passphrase") : null;
                Task<SshSession> connection = SshSession.ConnectWithPrivateKeyAsync("127.0.0.1", port, "test", path,
                    passphrase, 80, 24, RejectHostKey, timeout.Token);
                using TcpClient accepted = await listener.AcceptTcpClientAsync(timeout.Token);
                accepted.Close();
                await Assert.ThrowsAnyAsync<Exception>(async () => await connection);
            }
            finally
            {
                listener.Stop();
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task IncorrectPassphraseFailsBeforeOpeningNetworkConnection()
    {
        using RSA rsa = RSA.Create(2048);
        string key = rsa.ExportEncryptedPkcs8PrivateKeyPem("correct passphrase", new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 1000));
        string path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, key, TestContext.Current.CancellationToken);
            TcpListener listener = new(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                Exception error = await Assert.ThrowsAnyAsync<Exception>(() => SshSession.ConnectWithPrivateKeyAsync("127.0.0.1", port, "test", path, Encoding.UTF8.GetBytes("wrong passphrase"), 80, 24, RejectHostKey, TestContext.Current.CancellationToken));
                Assert.IsNotType<SocketException>(error);
                Assert.False(listener.Pending());
            }
            finally
            {
                listener.Stop();
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task MissingPrivateKeyFileIsReported()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        await Assert.ThrowsAsync<FileNotFoundException>(() => SshSession.ConnectWithPrivateKeyAsync("127.0.0.1", 22, "test", path, null, 80, 24, RejectHostKey, TestContext.Current.CancellationToken));
    }

    private static SshHostKeyDecision RejectHostKey(SshHostKey key) => new(SshHostKeyStatus.Unknown, null, null);
}
