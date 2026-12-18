using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace YACMan.Rdp;

[SupportedOSPlatform("windows")]
internal static class RdpGatewayCookie
{
    public static string Protect(ReadOnlySpan<byte> token)
    {
        if (token.IsEmpty)
        {
            throw new ArgumentException("The gateway access token cannot be empty.", nameof(token));
        }

        UTF8Encoding utf8 = new(false, true);
        char[] chars = new char[utf8.GetCharCount(token)];
        byte[]? plaintext = null;
        byte[]? ciphertext = null;
        try
        {
            utf8.GetChars(token, chars);
            if (chars.AsSpan().Contains('\0'))
            {
                throw new ArgumentException("The gateway access token cannot contain a null character.", nameof(token));
            }
            plaintext = new byte[Encoding.Unicode.GetByteCount(chars) + sizeof(char)];
            Encoding.Unicode.GetBytes(chars, plaintext);
            ciphertext = ProtectedData.Protect(plaintext, null, DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(ciphertext);
        }
        finally
        {
            Array.Clear(chars);
            if (plaintext is not null)
            {
                CryptographicOperations.ZeroMemory(plaintext);
            }
            if (ciphertext is not null)
            {
                CryptographicOperations.ZeroMemory(ciphertext);
            }
        }
    }
}
