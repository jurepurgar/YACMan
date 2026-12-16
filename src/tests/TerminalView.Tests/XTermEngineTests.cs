using System.Text;
using TerminalView;
using Xunit;

namespace TerminalView.Tests;

public sealed class XTermEngineTests
{
    [Fact]
    public void SplitUtf8AndAnsiSequencesAreInterpretedAcrossWrites()
    {
        using var engine = new XTermEngine(20, 3);
        byte[] bytes = Encoding.UTF8.GetBytes("A\u001b[31m\u00e9\u001b[0mZ");
        engine.Write(bytes.AsSpan(0, 7));
        engine.Write(bytes.AsSpan(7));
        TerminalScreen screen = engine.CaptureScreen();
        Assert.Equal("A", screen.Cells[0, 0].Text);
        Assert.Equal("\u00e9", screen.Cells[0, 1].Text);
        Assert.Equal(new TerminalColor(205, 0, 0), screen.Cells[0, 1].Foreground);
        Assert.Equal("Z", screen.Cells[0, 2].Text);
        Assert.NotEqual(screen.Cells[0, 1].Foreground, screen.Cells[0, 2].Foreground);
    }

    [Fact]
    public void ApplicationCursorModeChangesGeneratedInput()
    {
        using var engine = new XTermEngine();
        Assert.Equal("\u001b[A", engine.GetKeyInput(TerminalKey.Up, TerminalModifiers.None));
        engine.Write(Encoding.UTF8.GetBytes("\u001b[?1h"));
        Assert.Equal("\u001bOA", engine.GetKeyInput(TerminalKey.Up, TerminalModifiers.None));
    }

    [Fact]
    public void TerminalQueryProducesDataForTheHost()
    {
        using var engine = new XTermEngine();
        string? response = null;
        engine.DataToSend += (_, data) => response = data;
        engine.Write(Encoding.UTF8.GetBytes("\u001b[6n"));
        Assert.Equal("\u001b[1;1R", response);
    }

    [Fact]
    public void TrueColorAndInverseAreCapturedForRendering()
    {
        using var engine = new XTermEngine(10, 2);
        engine.Write(Encoding.UTF8.GetBytes("\u001b[38;2;12;34;56;48;5;196;7mX"));
        TerminalCell cell = engine.CaptureScreen().Cells[0, 0];
        Assert.Equal(new TerminalColor(255, 0, 0), cell.Foreground);
        Assert.Equal(new TerminalColor(12, 34, 56), cell.Background);
    }

    [Fact]
    public void AlternateScreenRestoresNormalScreen()
    {
        using var engine = new XTermEngine(10, 2);
        engine.Write(Encoding.UTF8.GetBytes("normal\u001b[?1049halternate"));
        Assert.Equal("a", engine.CaptureScreen().Cells[0, 0].Text);
        engine.Write(Encoding.UTF8.GetBytes("\u001b[?1049l"));
        Assert.Equal("n", engine.CaptureScreen().Cells[0, 0].Text);
    }

    [Fact]
    public void SelectionHandlesReverseDragWrappedLinesAndBufferChange()
    {
        using var engine = new XTermEngine(5, 3);
        engine.Write(Encoding.UTF8.GetBytes("abcdefghi"));
        engine.StartSelection(2, 1);
        engine.UpdateSelection(1, 0);
        engine.EndSelection();
        Assert.Equal("bcdefgh", engine.GetSelectionText());
        TerminalScreen screen = engine.CaptureScreen();
        Assert.False(screen.Cells[0, 0].Selected);
        Assert.True(screen.Cells[0, 1].Selected);
        Assert.True(screen.Cells[1, 2].Selected);
        Assert.False(screen.Cells[1, 3].Selected);
        engine.Write(Encoding.UTF8.GetBytes("\u001b[?1049h"));
        Assert.False(engine.HasSelection);
    }

    [Fact]
    public void SelectionTracksScrollbackViewport()
    {
        using var engine = new XTermEngine(10, 2);
        engine.Write(Encoding.UTF8.GetBytes("one\r\ntwo\r\nthree"));
        engine.Scroll(-1);
        engine.StartSelection(0, 0);
        engine.UpdateSelection(2, 0);
        engine.EndSelection();
        Assert.Equal("one", engine.GetSelectionText());
        engine.Scroll(1);
        Assert.False(engine.CaptureScreen().Cells[0, 0].Selected);
        engine.Scroll(-1);
        Assert.True(engine.CaptureScreen().Cells[0, 0].Selected);
        Assert.Equal("one", engine.GetSelectionText());
    }

    [Fact]
    public void SelectionPreservesHardLineBreaks()
    {
        using var engine = new XTermEngine(5, 3);
        engine.Write(Encoding.UTF8.GetBytes("abc\r\ndef"));
        engine.StartSelection(0, 0);
        engine.UpdateSelection(2, 1);
        engine.EndSelection();
        Assert.Equal("abc  \ndef", engine.GetSelectionText());
    }

    [Theory]
    [InlineData(false, "first\rsecond")]
    [InlineData(true, "\u001b[200~first\rsecond\u001b[201~")]
    public void PasteUsesTerminalModesAndNormalizesLineEndings(bool bracketed, string expected)
    {
        using var engine = new XTermEngine();
        string? sent = null;
        engine.DataToSend += (_, data) => sent = data;
        if (bracketed)
        {
            engine.Write(Encoding.UTF8.GetBytes("\u001b[?2004h"));
        }
        engine.Paste("first\r\nsecond");
        Assert.Equal(expected, sent);
    }

    [Fact]
    public void ResizeUpdatesScreenDimensionsAndRejectsInvalidSizes()
    {
        using var engine = new XTermEngine();
        engine.Resize(40, 10);
        TerminalScreen screen = engine.CaptureScreen();
        Assert.Equal(40, screen.Columns);
        Assert.Equal(10, screen.Rows);
        Assert.Equal(10, screen.Cells.GetLength(0));
        Assert.Equal(40, screen.Cells.GetLength(1));
        Assert.Throws<ArgumentOutOfRangeException>(() => engine.Resize(0, 10));
    }
}
