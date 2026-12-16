using YACMan.Core.ConnectionSettings.Ssh;
using Xunit;

namespace YACMan.Core.Tests;

public sealed class SshHostKeyTests
{
    private static SshHostKey Key(string host = "server.example", int port = 22, string algorithm = "ssh-ed25519", byte[]? bytes = null) =>
        new(host, port, algorithm, bytes ?? [1, 2, 3]);

    [Fact]
    public void UnknownEndpointsDoNotMatchDifferentHostOrPort()
    {
        SshHostKey presented = Key();
        SshHostKeyDecision decision = SshHostKeyPolicy.Evaluate(presented, [Key(host: "other.example")], [Key(port: 2222)]);
        Assert.Equal(SshHostKeyStatus.Unknown, decision.Status);
        Assert.Null(decision.Scope);
        Assert.Null(decision.TrustedKey);
    }

    [Fact]
    public void FileTrustTakesPrecedenceAndNeverFallsBackAfterMismatch()
    {
        SshHostKey presented = Key(host: "SERVER.EXAMPLE");
        SshHostKey file = Key(bytes: [4, 5, 6]);
        SshHostKey application = Key();
        SshHostKeyDecision decision = SshHostKeyPolicy.Evaluate(presented, [file], [application]);
        Assert.Equal(SshHostKeyStatus.Changed, decision.Status);
        Assert.Equal(SshHostKeyScope.ConnectionFile, decision.Scope);
        Assert.Same(file, decision.TrustedKey);
    }

    [Fact]
    public void ApplicationTrustIsUsedWhenFileHasNoMatchingEndpoint()
    {
        SshHostKey application = Key();
        SshHostKeyDecision decision = SshHostKeyPolicy.Evaluate(Key(host: "SERVER.EXAMPLE"), [Key(port: 23)], [application]);
        Assert.Equal(SshHostKeyStatus.Match, decision.Status);
        Assert.Equal(SshHostKeyScope.Application, decision.Scope);
        Assert.Same(application, decision.TrustedKey);
    }

    [Fact]
    public void ComparisonUsesKeyBytesRatherThanNegotiatedAlgorithmName()
    {
        SshHostKeyDecision decision = SshHostKeyPolicy.Evaluate(Key(algorithm: "rsa-sha2-512"),
            [Key(algorithm: "rsa-sha2-256")], []);
        Assert.Equal(SshHostKeyStatus.Match, decision.Status);
    }

    [Fact]
    public void DuplicateMatchingEndpointsAreRejected()
    {
        Assert.Throws<ArgumentException>(() => SshHostKeyPolicy.Evaluate(Key(), [Key(), Key(host: "SERVER.EXAMPLE")], []));
        Assert.Throws<ArgumentException>(() => SshHostKeyPolicy.Evaluate(Key(), [Key()], [Key(), Key()]));
    }

    [Fact]
    public void KeyBytesAreCopiedAndFingerprintUsesSha256()
    {
        byte[] source = [1, 2, 3];
        SshHostKey key = Key(bytes: source);
        source[0] = 9;
        byte[] copy = key.GetKey();
        copy[1] = 9;
        Assert.Equal(new byte[] { 1, 2, 3 }, key.GetKey());
        Assert.Equal("SHA256:A5BYxvLAy0ksUzsKTRTvd8wPeKvMztUofYShogEc+4E", key.Fingerprint);
    }

    [Fact]
    public void InvalidKeysAndEndpointsAreRejected()
    {
        Assert.Throws<ArgumentException>(() => Key(host: " "));
        Assert.Throws<ArgumentOutOfRangeException>(() => Key(port: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Key(port: 65536));
        Assert.Throws<ArgumentException>(() => Key(algorithm: ""));
        Assert.Throws<ArgumentException>(() => Key(bytes: []));
        Assert.Throws<ArgumentNullException>(() => new SshHostKey("host", 22, "ssh-ed25519", null!));
    }
}
