using System.Security.Cryptography;
using Xunit;
using YACMan.Abstractions.Secrets;
using YACMan.Core.Secrets;
using YACMan.Secrets.Dpapi;
using TestProtector = YACMan.Core.Tests.Protector;

namespace YACMan.Core.Tests;

public class SecretStoreTests
{
    private static SecretReference Reference() => new(Guid.NewGuid(), Guid.NewGuid());
    private static ValueTask<SecretValue?> NoPrompt(SecretPrompt prompt, CancellationToken token) =>
        throw new InvalidOperationException("Unexpected prompt.");

    [Fact]
    public void TestProtectorChecksConfigurationTypeAndExtractsKeyIdentifiers()
    {
        TestProtector configured = new(requiresConfiguration: true);
        TestProtector unconfigured = new();
        TestProtectorConfiguration configuration = new("key");

        Assert.Equal(typeof(TestProtectorConfiguration), configured.ConfigurationType);
        Assert.Equal(typeof(EmptySecretProtectionConfiguration), unconfigured.ConfigurationType);
        Assert.Throws<SecretProtectionException>(() => configured.Protect([1], EmptySecretProtectionConfiguration.Instance));
        Assert.Throws<SecretProtectionException>(() => unconfigured.Protect([1], configuration));
        Assert.Equal("key", configured.GetConfiguredKeyIdentifier(configuration));
        byte[] ciphertext = configured.Protect([1], configuration);
        Assert.Equal("key", configured.GetKeyIdentifier(ciphertext.AsSpan()));
        Assert.Equal(new byte[] { 1 }, configured.Unprotect(ciphertext, configuration));
        Assert.Null(unconfigured.GetConfiguredKeyIdentifier(EmptySecretProtectionConfiguration.Instance));
    }

    [Fact]
    public void DpapiRejectsWrongConfigurationType()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        DpapiSecretProtector protector = new();
        Assert.Equal(typeof(EmptySecretProtectionConfiguration), protector.ConfigurationType);
        Assert.Throws<SecretProtectionException>(() =>
        {
            if (OperatingSystem.IsWindows())
            {
                protector.Protect([1], new TestProtectorConfiguration("key"));
            }
        });
    }

    [Fact]
    public async Task SessionCacheRoundTripsVariableLengthValues()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using SecretStore store = new([]);
        foreach (int length in new[] { 0, 1, 15, 16, 17 })
        {
            SecretReference reference = Reference();
            store.Add(new(reference, SecretKind.GatewayToken, "Gateway"));
            byte[] expected = Enumerable.Range(0, length).Select(static value => (byte)value).ToArray();
            using SecretValue? first = await store.ResolveAsync(reference,
                (request, token) => ValueTask.FromResult<SecretValue?>(new SecretValue(expected)), TestContext.Current.CancellationToken);
            using SecretValue? second = await store.ResolveAsync(reference, NoPrompt, TestContext.Current.CancellationToken);
            Assert.Equal(expected, first!.Bytes.ToArray());
            Assert.Equal(expected, second!.Bytes.ToArray());
        }
    }

    [Fact]
    public void ProtectorIdsListsRegisteredPersistentProvidersOnly()
    {
        TestProtector first = new("first", 0xAA);
        TestProtector second = new("second", 0xAA);
        SecretStore store = new([first, second]);
        Assert.Equal(new[] { "first", "second" }, store.ProtectorIds);
        store.Dispose();
        Assert.Throws<ObjectDisposedException>(() => store.ProtectorIds);
    }

    [Fact]
    public async Task ProtectedSecretRoundTripsAndDefensivelyCopiesCiphertext()
    {
        TestProtector provider = new(mask: 0xAA);
        using SecretStore store = new([provider]);
        SecretReference reference = Reference();
        using SecretValue input = new([1, 2, 3]);
        ProtectedSecret secret = store.Protect(reference, SecretKind.UsernamePassword, "Account", provider.Id, input, "user", "domain");
        byte[] ciphertext = secret.GetCiphertext()!;
        Assert.NotEqual(input.Bytes.ToArray(), ciphertext);
        ciphertext[0] = 0;
        store.Add(secret);
        using SecretValue? resolved = await store.ResolveAsync(reference, NoPrompt, TestContext.Current.CancellationToken);
        Assert.Equal(new byte[] { 1, 2, 3 }, resolved!.Bytes.ToArray());
        Assert.Equal("user", secret.Username);
        Assert.Equal("domain", secret.Domain);
        Assert.Equal(provider.Id, secret.ProviderId);
    }

    [Fact]
    public async Task MemoryOnlyPromptsOnceAndDoesNotPersistSessionCiphertext()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using SecretStore store = new([]);
        SecretReference reference = Reference();
        store.Add(new(reference, SecretKind.GatewayToken, "Gateway"));
        int prompts = 0;
        ValueTask<SecretValue?> Prompt(SecretPrompt request, CancellationToken token)
        {
            prompts++;
            Assert.Equal(SecretKind.GatewayToken, request.Secret.Kind);
            Assert.Equal(SecretPromptReason.NotSaved, request.Reason);
            return ValueTask.FromResult<SecretValue?>(new SecretValue([4, 5]));
        }
        using SecretValue? first = await store.ResolveAsync(reference, Prompt, TestContext.Current.CancellationToken);
        using SecretValue? second = await store.ResolveAsync(reference, Prompt, TestContext.Current.CancellationToken);
        Assert.Equal(new byte[] { 4, 5 }, first!.Bytes.ToArray());
        Assert.Equal(new byte[] { 4, 5 }, second!.Bytes.ToArray());
        Assert.Equal(1, prompts);
        Assert.True(Assert.Single(store.Snapshot()).IsMemoryOnly);
        Assert.Null(Assert.Single(store.Snapshot()).GetCiphertext());
    }

    [Fact]
    public async Task FailedDecryptionPromptsAndPreservesSavedCiphertext()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        TestProtector saved = new("saved", 0xAA) { FailUnprotect = true };
        using SecretStore store = new([saved]);
        SecretReference reference = Reference();
        byte[] original = [9, 8, 7];
        store.Add(new(reference, SecretKind.UsernamePassword, "Account", saved.Id, original));
        using SecretValue? value = await store.ResolveAsync(reference, (request, token) =>
        {
            Assert.Equal(SecretPromptReason.DecryptionFailed, request.Reason);
            Assert.Equal("Decryption failed.", request.Detail);
            return ValueTask.FromResult<SecretValue?>(new SecretValue([6]));
        }, TestContext.Current.CancellationToken);
        Assert.Equal(new byte[] { 6 }, value!.Bytes.ToArray());
        Assert.Equal(original, Assert.Single(store.Snapshot()).GetCiphertext());
        using SecretValue? cached = await store.ResolveAsync(reference, NoPrompt, TestContext.Current.CancellationToken);
        Assert.Equal(new byte[] { 6 }, cached!.Bytes.ToArray());
    }

    [Fact]
    public async Task UnknownProviderIsReportedAndCiphertextIsPreserved()
    {
        using SecretStore store = new([]);
        SecretReference reference = Reference();
        store.Add(new(reference, SecretKind.GatewayCookie, "Cookie", "future", [7]));
        using SecretValue? result = await store.ResolveAsync(reference, (request, token) =>
        {
            Assert.Equal(SecretPromptReason.ProviderUnavailable, request.Reason);
            Assert.Contains("future", request.Detail);
            return ValueTask.FromResult<SecretValue?>(null);
        }, TestContext.Current.CancellationToken);
        Assert.Null(result);
        Assert.Equal(new byte[] { 7 }, Assert.Single(store.Snapshot()).GetCiphertext());
    }

    [Fact]
    public async Task SessionProtectionFailureDisposesPromptedValueAndDoesNotCacheItOutsideWindows()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using SecretStore store = new([]);
        SecretReference reference = Reference();
        store.Add(new(reference, SecretKind.UsernamePassword, "Account"));
        SecretValue prompted = new([1]);
        await Assert.ThrowsAsync<SecretProtectionException>(async () => await store.ResolveAsync(reference,
            (request, token) => ValueTask.FromResult<SecretValue?>(prompted), TestContext.Current.CancellationToken));
        Assert.Throws<ObjectDisposedException>(() => prompted.Bytes);
        Assert.Null(Assert.Single(store.Snapshot()).GetCiphertext());

        int prompts = 0;
        Assert.Null(await store.ResolveAsync(reference, (request, token) =>
        {
            prompts++;
            return ValueTask.FromResult<SecretValue?>(null);
        }, TestContext.Current.CancellationToken));
        Assert.Equal(1, prompts);
    }

    [Fact]
    public async Task ConcurrentRequestsForSameSecretPromptOnlyOnce()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using SecretStore store = new([]);
        SecretReference reference = Reference();
        store.Add(new(reference, SecretKind.GatewayToken, "Gateway"));
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int prompts = 0;
        async ValueTask<SecretValue?> Prompt(SecretPrompt request, CancellationToken token)
        {
            Interlocked.Increment(ref prompts);
            entered.SetResult();
            await release.Task;
            return new SecretValue([3, 4]);
        }
        Task<SecretValue?> first = store.ResolveAsync(reference, Prompt, TestContext.Current.CancellationToken).AsTask();
        await entered.Task;
        Task<SecretValue?> second = store.ResolveAsync(reference, Prompt, TestContext.Current.CancellationToken).AsTask();
        release.SetResult();
        using SecretValue? firstValue = await first;
        using SecretValue? secondValue = await second;
        Assert.Equal(1, prompts);
        Assert.Equal(new byte[] { 3, 4 }, firstValue!.Bytes.ToArray());
        Assert.Equal(new byte[] { 3, 4 }, secondValue!.Bytes.ToArray());
    }

    [Fact]
    public async Task CancelAfterPromptClearsValueAndDoesNotCacheIt()
    {
        using SecretStore store = new([]);
        SecretReference reference = Reference();
        store.Add(new(reference, SecretKind.GatewayCookie, "Cookie"));
        using CancellationTokenSource cancellation = new();
        SecretValue entered = new([3]);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await store.ResolveAsync(reference, (request, token) =>
        {
            cancellation.Cancel();
            return ValueTask.FromResult<SecretValue?>(entered);
        }, cancellation.Token));
        Assert.Throws<ObjectDisposedException>(() => entered.Bytes);
        Assert.Null(await store.ResolveAsync(reference, (request, token) => ValueTask.FromResult<SecretValue?>(null), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task RemovingSecretClearsItsSessionAndRequiresRegistration()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using SecretStore store = new([]);
        SecretReference reference = Reference();
        store.Add(new(reference, SecretKind.UsernamePassword, "Account"));
        using SecretValue? value = await store.ResolveAsync(reference, (request, token) => ValueTask.FromResult<SecretValue?>(new([1])), TestContext.Current.CancellationToken);
        store.Remove(reference);
        await Assert.ThrowsAsync<KeyNotFoundException>(async () => await store.ResolveAsync(reference, NoPrompt, TestContext.Current.CancellationToken));
        store.Add(new(reference, SecretKind.UsernamePassword, "Account"));
        Assert.Null(await store.ResolveAsync(reference, (request, token) => ValueTask.FromResult<SecretValue?>(null), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void SecretValueDisposalClearsBorrowedMemory()
    {
        SecretValue value = new([1, 2, 3]);
        ReadOnlyMemory<byte> borrowed = value.Bytes;
        value.Dispose();
        Assert.Equal(new byte[3], borrowed.ToArray());
        Assert.Throws<ObjectDisposedException>(() => value.Bytes);
    }

    [Fact]
    public async Task CorruptDpapiCiphertextPromptsAndRemainsUnchanged()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        DpapiSecretProtector dpapi = new();
        using SecretStore store = new([dpapi]);
        SecretReference reference = Reference();
        byte[] ciphertext = [1, 2, 3];
        store.Add(new(reference, SecretKind.GatewayToken, "Gateway", dpapi.Id, ciphertext));
        using SecretValue? value = await store.ResolveAsync(reference, (request, token) =>
        {
            Assert.Equal(SecretPromptReason.DecryptionFailed, request.Reason);
            return ValueTask.FromResult<SecretValue?>(new SecretValue([4, 5]));
        }, TestContext.Current.CancellationToken);
        Assert.Equal(new byte[] { 4, 5 }, value!.Bytes.ToArray());
        using SecretValue? cached = await store.ResolveAsync(reference, NoPrompt, TestContext.Current.CancellationToken);
        Assert.Equal(new byte[] { 4, 5 }, cached!.Bytes.ToArray());
        Assert.Equal(ciphertext, Assert.Single(store.Snapshot()).GetCiphertext());
    }

    [Fact]
    public async Task DpapiProtectsAndRestoresActualDataOnWindows()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        DpapiSecretProtector dpapi = new();
        using SecretStore store = new([dpapi]);
        using SecretValue input = new([42, 0, 101, 255]);
        ProtectedSecret secret = store.Protect(Reference(), SecretKind.UsernamePassword, "Account", dpapi.Id, input);
        Assert.NotEqual(input.Bytes.ToArray(), secret.GetCiphertext());
        store.Add(secret);
        using SecretValue? result = await store.ResolveAsync(secret.Reference, NoPrompt, TestContext.Current.CancellationToken);
        Assert.Equal(input.Bytes.ToArray(), result!.Bytes.ToArray());
        byte[] broken = secret.GetCiphertext()!;
        CryptographicOperations.ZeroMemory(broken);
        Assert.Throws<SecretProtectionException>(() =>
        {
            if (OperatingSystem.IsWindows())
            {
                dpapi.Unprotect(broken, EmptySecretProtectionConfiguration.Instance);
            }
        });
    }
}
