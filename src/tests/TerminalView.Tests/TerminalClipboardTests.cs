using System.Reflection;
using Xunit;

namespace TerminalView.Tests;

public sealed class TerminalClipboardTests
{
    [Fact]
    public void DragAndRightClickCopiesThenRightClickPastes()
    {
        RunSta(() =>
        {
            string? clipboard = null;
            using var terminal = new TerminalControl(new XTermEngine(), text => clipboard = text, () => clipboard ?? string.Empty)
            {
                Size = new Size(200, 80)
            };
            terminal.CreateControl();
            terminal.Write("hello");
            string? sent = null;
            terminal.DataToSend += (_, data) => sent = data;
            Mouse(terminal, "OnMouseDown", MouseButtons.Left, 1, 1);
            Mouse(terminal, "OnMouseMove", MouseButtons.Left, 21, 1);
            Mouse(terminal, "OnMouseUp", MouseButtons.Left, 21, 1);
            using var image = new Bitmap(200, 80);
            terminal.DrawToBitmap(image, new Rectangle(0, 0, 200, 80));
            Assert.Equal(Color.FromArgb(65, 95, 140).ToArgb(), image.GetPixel(1, 1).ToArgb());
            Mouse(terminal, "OnMouseDown", MouseButtons.Right, 1, 1);
            Assert.Equal("hel", clipboard);
            Assert.Null(sent);
            Mouse(terminal, "OnMouseDown", MouseButtons.Right, 1, 1);
            Assert.Equal("hel", sent);
        });
    }

    [Fact]
    public void SingleCellDragCopiesOneCharacter()
    {
        RunSta(() =>
        {
            string? clipboard = null;
            using var terminal = new TerminalControl(new XTermEngine(), text => clipboard = text, () => string.Empty) { Size = new Size(200, 80) };
            terminal.CreateControl();
            terminal.Write("hello");
            Mouse(terminal, "OnMouseDown", MouseButtons.Left, 1, 1);
            Mouse(terminal, "OnMouseMove", MouseButtons.Left, 3, 1);
            Mouse(terminal, "OnMouseUp", MouseButtons.Left, 3, 1);
            Mouse(terminal, "OnMouseDown", MouseButtons.Right, 1, 1);
            Assert.Equal("h", clipboard);
        });
    }

    [Fact]
    public void ShortcutsCopyAndPasteWithoutInterceptingCtrlC()
    {
        RunSta(() =>
        {
            string? clipboard = null;
            using var terminal = new TerminalControl(new XTermEngine(), text => clipboard = text, () => "paste") { Size = new Size(200, 80) };
            terminal.CreateControl();
            terminal.Write("hello");
            Mouse(terminal, "OnMouseDown", MouseButtons.Left, 1, 1);
            Mouse(terminal, "OnMouseMove", MouseButtons.Left, 21, 1);
            Mouse(terminal, "OnMouseUp", MouseButtons.Left, 21, 1);
            string? sent = null;
            terminal.DataToSend += (_, data) => sent = data;
            Assert.True(Command(terminal, Keys.Control | Keys.Shift | Keys.C));
            Assert.Equal("hel", clipboard);
            Assert.True(Command(terminal, Keys.Control | Keys.Shift | Keys.V));
            Assert.Equal("paste", sent);
            sent = null;
            var onKeyPress = typeof(TerminalControl).GetMethod("OnKeyPress", BindingFlags.Instance | BindingFlags.NonPublic)!;
            onKeyPress.Invoke(terminal, [new KeyPressEventArgs('\u0003')]);
            Assert.Equal("\u0003", sent);
        });
    }

    private static void Mouse(TerminalControl terminal, string method, MouseButtons buttons, int x, int y)
    {
        typeof(TerminalControl).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(terminal, [new MouseEventArgs(buttons, 1, x, y, 0)]);
    }

    private static bool Command(TerminalControl terminal, Keys keys)
    {
        var method = typeof(TerminalControl).GetMethod("ProcessCmdKey", BindingFlags.Instance | BindingFlags.NonPublic)!;
        return (bool)method.Invoke(terminal, [Message.Create(IntPtr.Zero, 0, IntPtr.Zero, IntPtr.Zero), keys])!;
    }

    private static void RunSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
        }
    }
}
