using System.Reflection;
using System.Runtime.InteropServices;
using Xunit;

namespace TerminalView.Tests;

public sealed partial class TerminalControlTests
{
    [Fact]
    public void RendersAnsiBackgroundAndReportsEngineResponses()
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var terminal = new TerminalControl { Size = new Size(200, 80) };
                string? response = null;
                terminal.DataToSend += (_, data) => response = data;
                terminal.Write("\u001b[41m \u001b[0m\u001b[6n");
                using var image = new Bitmap(200, 80);
                terminal.DrawToBitmap(image, new Rectangle(0, 0, 200, 80));
                Assert.Equal(Color.FromArgb(205, 0, 0).ToArgb(), image.GetPixel(2, 2).ToArgb());
                Assert.Equal("\u001b[1;2R", response);
                Assert.True(terminal.Columns > 1);
                Assert.True(terminal.Rows > 1);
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

    [Theory]
    [InlineData('\\', true, true, true, "\\")]
    [InlineData('@', true, true, true, "@")]
    [InlineData('a', true, false, false, "\u0001")]
    [InlineData('a', false, true, false, "\u001ba")]
    [InlineData('a', true, true, false, "\u001b\u0001")]
    public void CharacterInputRespectsAltGr(char character, bool control, bool alt, bool rightAlt, string expected)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                byte[] original = new byte[256];
                Assert.NotEqual(0, GetKeyboardState(original));
                try
                {
                    var state = new byte[256];
                    state[(int)Keys.ControlKey] = control ? (byte)0x80 : (byte)0;
                    state[(int)Keys.Menu] = alt ? (byte)0x80 : (byte)0;
                    state[(int)Keys.RMenu] = rightAlt ? (byte)0x80 : (byte)0;
                    Assert.NotEqual(0, SetKeyboardState(state));
                    using var terminal = new TerminalControl();
                    string? sent = null;
                    terminal.DataToSend += (_, data) => sent = data;
                    var onKeyPress = typeof(TerminalControl).GetMethod("OnKeyPress", BindingFlags.Instance | BindingFlags.NonPublic)!;
                    onKeyPress.Invoke(terminal, [new KeyPressEventArgs(character)]);
                    Assert.Equal(expected, sent);
                }
                finally
                {
                    Assert.NotEqual(0, SetKeyboardState(original));
                }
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

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial int GetKeyboardState([Out] byte[] state);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial int SetKeyboardState(byte[] state);
}
