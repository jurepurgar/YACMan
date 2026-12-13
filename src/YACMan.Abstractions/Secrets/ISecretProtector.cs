namespace YACMan.Abstractions.Secrets;

// Return newly owned buffers; report protection failures with SecretProtectionException.
public interface ISecretProtector
{
    string Id { get; }
    byte[] Protect(ReadOnlySpan<byte> plaintext);
    byte[] Unprotect(ReadOnlySpan<byte> ciphertext);
}

public sealed class SecretProtectionException(string message, Exception? innerException = null) : Exception(message, innerException)
{
}
