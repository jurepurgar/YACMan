namespace TerminalView;

[Flags]
public enum TerminalModifiers { None = 0, Shift = 1, Alt = 2, Control = 4 }

public enum TerminalKey
{
    Enter, Tab, Backspace, Escape, Up, Down, Left, Right, Home, End, PageUp, PageDown,
    Insert, Delete, F1, F2, F3, F4, F5, F6, F7, F8, F9, F10, F11, F12
}

public readonly record struct TerminalColor(byte Red, byte Green, byte Blue);

public readonly record struct TerminalCell(
    string Text, int Width, TerminalColor Foreground, TerminalColor Background,
    bool Bold, bool Italic, bool Underline, bool StrikeThrough, bool Invisible, bool Selected = false);

public sealed record TerminalScreen(
    int Columns, int Rows, TerminalCell[,] Cells, int CursorColumn, int CursorRow, bool CursorVisible);
