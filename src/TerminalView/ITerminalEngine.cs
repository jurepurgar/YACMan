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
    bool HasSelection { get; }
    // Selection coordinates are inclusive cells relative to the current viewport.
    void StartSelection(int column, int row);
    void UpdateSelection(int column, int row);
    void EndSelection();
    void ClearSelection();
    string GetSelectionText();
    // Paste sends data through DataToSend according to the active terminal modes.
    void Paste(string text);
    TerminalScreen CaptureScreen();
}
