using System.Runtime.Versioning;
using System.Security.Cryptography;
using YACMan.Abstractions.Secrets;

namespace YACMan.Secrets.Dpapi;

[SupportedOSPlatform("windows")]
public sealed class DpapiSecretProtector : ISecretProtector
{
    public const string ProviderId = "dpapi-current-user-v1";
    public string Id => ProviderId;

    public byte[] Protect(ReadOnlySpan<byte> plaintext)
    {
        byte[] copy = plaintext.ToArray();
        try
        {
            return ProtectedData.Protect(copy, null, DataProtectionScope.CurrentUser);
        }
        catch (CryptographicException exception)
        {
            throw new SecretProtectionException("DPAPI could not protect the secret.", exception);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(copy);
        }
    }

    public byte[] Unprotect(ReadOnlySpan<byte> ciphertext)
    {
        try
        {
            return ProtectedData.Unprotect(ciphertext.ToArray(), null, DataProtectionScope.CurrentUser);
        }
        catch (CryptographicException exception)
        {
            throw new SecretProtectionException("DPAPI could not decrypt the secret for the current Windows user.", exception);
        }
    }
}
