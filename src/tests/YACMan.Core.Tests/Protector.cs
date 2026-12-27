using System.Text;
using YACMan.Abstractions.Secrets;

namespace YACMan.Core.Tests;

internal sealed record TestProtectorConfiguration(string Key);

// A reversible test double, not a cryptographic protection mechanism.
internal sealed class Protector(string id = "test", byte mask = 0, bool requiresConfiguration = false) : ISecretProtector
{
    public string Id => id;
    public bool RequiresConfiguration => requiresConfiguration;
    public Type ConfigurationType => requiresConfiguration ? typeof(TestProtectorConfiguration) : typeof(EmptySecretProtectionConfiguration);
    public bool FailProtect { get; set; }
    public bool FailUnprotect { get; set; }
    public string? UnavailableConfiguration { get; set; }
    public int ProtectCount { get; private set; }

    public byte[] Protect<TConfiguration>(ReadOnlySpan<byte> plaintext, TConfiguration configuration)
    {
        ProtectCount++;
        if (FailProtect)
        {
            throw new SecretProtectionException("Protection failed.");
        }
        string? key = GetConfiguredKeyIdentifier(configuration);
        byte[] transformed = [.. plaintext.ToArray().Select(value => (byte)(value ^ mask))];
        if (requiresConfiguration)
        {
            return [.. Encoding.UTF8.GetBytes(key + ":"), .. transformed];
        }
        return transformed;
    }

    public byte[] Unprotect<TConfiguration>(ReadOnlySpan<byte> ciphertext, TConfiguration configuration)
    {
        if (FailUnprotect)
        {
            throw new SecretProtectionException("Decryption failed.");
        }
        string? configured = GetConfiguredKeyIdentifier(configuration);
        if (requiresConfiguration)
        {
            if (configured == UnavailableConfiguration || GetKeyIdentifier(ciphertext) != configured)
            {
                throw new SecretProtectionException("Configured key unavailable or incorrect.");
            }
            ciphertext = ciphertext[(ciphertext.IndexOf((byte)':') + 1)..];
        }
        return [.. ciphertext.ToArray().Select(value => (byte)(value ^ mask))];
    }

    public string? GetKeyIdentifier(ReadOnlySpan<byte> ciphertext)
    {
        if (!requiresConfiguration)
        {
            return null;
        }
        int separator = ciphertext.IndexOf((byte)':');
        if (separator < 0)
        {
            throw new SecretProtectionException("Invalid ciphertext.");
        }
        return Encoding.UTF8.GetString(ciphertext[..separator]);
    }
    public string? GetConfiguredKeyIdentifier<TConfiguration>(TConfiguration configuration)
    {
        if (requiresConfiguration)
        {
            return configuration is TestProtectorConfiguration configured
                ? configured.Key
                : throw new SecretProtectionException("Configuration required.");
        }
        if (configuration is not EmptySecretProtectionConfiguration)
        {
            throw new SecretProtectionException("Empty configuration required.");
        }
        return null;
    }
}
