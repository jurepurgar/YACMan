using System.Text;
using Xunit;
using YACMan.Core.ConnectionSettings.Mcp;

namespace YACMan.Core.Tests;

public sealed class McpTextFileTests
{
    [Theory]
    [InlineData("utf8")]
    [InlineData("utf8bom")]
    [InlineData("utf16le")]
    [InlineData("utf16be")]
    [InlineData("utf32le")]
    [InlineData("utf32be")]
    public void ReplacementsPreserveEncodingBomAndUnchangedLineEndings(string name)
    {
        Encoding encoding = name switch
        {
            "utf8" => new UTF8Encoding(false, true),
            "utf8bom" => new UTF8Encoding(true, true),
            "utf16le" => new UnicodeEncoding(false, true, true),
            "utf16be" => new UnicodeEncoding(true, true, true),
            "utf32le" => new UTF32Encoding(false, true, true),
            _ => new UTF32Encoding(true, true, true)
        };
        byte[] source = [.. encoding.GetPreamble(), .. encoding.GetBytes("first\r\nsetting=old\nlast\r")];
        byte[] edited = McpTextFile.Decode(source).Replace("setting=old", "setting=new");
        Assert.Equal<byte>([.. encoding.GetPreamble(), .. encoding.GetBytes("first\r\nsetting=new\nlast\r")], edited);
    }

    [Fact]
    public void RejectsAbsentAmbiguousInvalidAndOversizedContent()
    {
        McpTextFile text = McpTextFile.Decode(Encoding.UTF8.GetBytes("aaa"));
        Assert.Throws<InvalidOperationException>(() => text.Replace("missing", "new"));
        Assert.Throws<InvalidOperationException>(() => text.Replace("aa", "new"));
        Assert.Throws<ArgumentException>(() => text.Replace("", "new"));
        Assert.Throws<DecoderFallbackException>(() => McpTextFile.Decode([0xff]));
        Assert.Throws<InvalidOperationException>(() => McpTextFile.Decode([0, 1]));
        Assert.Throws<InvalidOperationException>(() => text.Replace("aaa", new string('x', McpTextFile.MaxBytes + 1)));
    }

    [Fact]
    public async Task ReadRejectsFilesLargerThanLimit()
    {
        using MemoryStream stream = new(new byte[McpTextFile.MaxBytes + 1]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => McpTextFile.ReadAsync(stream, TestContext.Current.CancellationToken));
    }
}
