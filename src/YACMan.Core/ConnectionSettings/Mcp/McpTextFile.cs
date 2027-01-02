using System.Text;

namespace YACMan.Core.ConnectionSettings.Mcp;

public sealed class McpTextFile
{
    public const int MaxBytes = 1024 * 1024;
    private readonly Encoding encoding;
    private readonly byte[] preamble;

    private McpTextFile(string text, Encoding encoding, byte[] preamble)
    {
        Text = text;
        this.encoding = encoding;
        this.preamble = preamble;
    }

    public string Text { get; }

    public static McpTextFile Decode(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (bytes.Length > MaxBytes)
        {
            throw new InvalidOperationException($"The file exceeds the {MaxBytes}-byte edit limit.");
        }
        ReadOnlySpan<byte> data = bytes;
        Encoding encoding;
        int prefix;
        if (data.StartsWith(new byte[] { 0xff, 0xfe, 0x00, 0x00 }))
        {
            encoding = new UTF32Encoding(false, true, true);
            prefix = 4;
        }
        else if (data.StartsWith(new byte[] { 0x00, 0x00, 0xfe, 0xff }))
        {
            encoding = new UTF32Encoding(true, true, true);
            prefix = 4;
        }
        else if (data.StartsWith(new byte[] { 0xff, 0xfe }))
        {
            encoding = new UnicodeEncoding(false, true, true);
            prefix = 2;
        }
        else if (data.StartsWith(new byte[] { 0xfe, 0xff }))
        {
            encoding = new UnicodeEncoding(true, true, true);
            prefix = 2;
        }
        else
        {
            prefix = data.StartsWith(new byte[] { 0xef, 0xbb, 0xbf }) ? 3 : 0;
            encoding = new UTF8Encoding(prefix != 0, true);
        }
        string text = encoding.GetString(data[prefix..]);
        if (text.Contains('\0'))
        {
            throw new InvalidOperationException("The file contains NUL characters and cannot be edited as text.");
        }
        return new(text, encoding, data[..prefix].ToArray());
    }

    public byte[] Replace(string oldText, string newText)
    {
        ArgumentException.ThrowIfNullOrEmpty(oldText);
        ArgumentNullException.ThrowIfNull(newText);
        if (oldText.Contains('\0') || newText.Contains('\0'))
        {
            throw new ArgumentException("Replacement text cannot contain NUL characters.");
        }
        int index = Text.IndexOf(oldText, StringComparison.Ordinal);
        if (index < 0)
        {
            throw new InvalidOperationException("The original text was not found. The file was not changed.");
        }
        if (Text.IndexOf(oldText, index + 1, StringComparison.Ordinal) >= 0)
        {
            throw new InvalidOperationException("The original text matches more than once. The file was not changed.");
        }
        string result = string.Concat(Text.AsSpan(0, index), newText, Text.AsSpan(index + oldText.Length));
        int count = encoding.GetByteCount(result);
        if ((long)count + preamble.Length > MaxBytes)
        {
            throw new InvalidOperationException($"The edited file would exceed the {MaxBytes}-byte edit limit.");
        }
        byte[] bytes = new byte[preamble.Length + count];
        preamble.CopyTo(bytes, 0);
        encoding.GetBytes(result, bytes.AsSpan(preamble.Length));
        return bytes;
    }

    public static async Task<byte[]> ReadAsync(Stream source, CancellationToken token)
    {
        using MemoryStream data = new();
        byte[] buffer = new byte[81920];
        while (true)
        {
            int count = await source.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, MaxBytes + 1 - (int)data.Length)), token).ConfigureAwait(false);
            if (count == 0)
            {
                return data.ToArray();
            }
            await data.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
            if (data.Length > MaxBytes)
            {
                throw new InvalidOperationException($"The file exceeds the {MaxBytes}-byte edit limit.");
            }
        }
    }
}
