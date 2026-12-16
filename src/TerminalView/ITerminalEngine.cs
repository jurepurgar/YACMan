namespace TerminalView;

// Implementations and their consumers are confined to the UI thread.
public interface ITerminalEngine : IDisposable
{
    event EventHandler<string>? DataToSend;
    int Columns { get; }
    int Rows { get; }
    void Write(ReadOnlySpan<byte> data);
    void Resize(int columns, int rows);
    void Scroll(int lines);
    string GetKeyInput(TerminalKey key, TerminalModifiers modifiers);
    string GetCharacterInput(char character, TerminalModifiers modifiers);
    TerminalScreen CaptureScreen();
}
