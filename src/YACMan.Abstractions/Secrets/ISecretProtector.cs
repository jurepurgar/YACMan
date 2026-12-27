namespace YACMan.Abstractions.Secrets;

// Return newly owned buffers; report protection failures with SecretProtectionException.
public interface ISecretProtector
{
    string Id { get; }
    string DisplayName => Id;
    bool RequiresConfiguration => false;
    Type ConfigurationType { get; }
    byte[] Protect<TConfiguration>(ReadOnlySpan<byte> plaintext, TConfiguration configuration);
    byte[] Unprotect<TConfiguration>(ReadOnlySpan<byte> ciphertext, TConfiguration configuration);
}

public sealed record EmptySecretProtectionConfiguration
{
    public static EmptySecretProtectionConfiguration Instance { get; } = new();
}

public sealed class SecretProtectionException(string message, Exception? innerException = null) : Exception(message, innerException)
{
}
