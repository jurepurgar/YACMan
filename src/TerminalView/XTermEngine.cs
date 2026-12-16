using XTerm;
using XTerm.Input;
using XTerm.Options;

namespace TerminalView;

public sealed class XTermEngine : ITerminalEngine
{
    private static readonly TerminalColor[] BasicColors =
    [
        new(0, 0, 0), new(205, 0, 0), new(0, 205, 0), new(205, 205, 0),
        new(0, 0, 238), new(205, 0, 205), new(0, 205, 205), new(229, 229, 229),
        new(127, 127, 127), new(255, 0, 0), new(0, 255, 0), new(255, 255, 0),
        new(92, 92, 255), new(255, 0, 255), new(0, 255, 255), new(255, 255, 255)
    ];
    private static readonly TerminalColor DefaultForeground = new(229, 229, 229);
    private static readonly TerminalColor DefaultBackground = new(0, 0, 0);
    private readonly Terminal terminal;

    public XTermEngine(int columns = 80, int rows = 24, int scrollback = 1000)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(columns);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rows);
        ArgumentOutOfRangeException.ThrowIfNegative(scrollback);
        terminal = new Terminal(new TerminalOptions { Cols = columns, Rows = rows, Scrollback = scrollback });
        terminal.DataReceived += (_, e) => DataToSend?.Invoke(this, e.Data);
        terminal.BufferChanged += (_, _) => terminal.Selection.ClearSelection();
    }

    public event EventHandler<string>? DataToSend;
    public int Columns => terminal.Cols;
    public int Rows => terminal.Rows;
    public void Write(ReadOnlySpan<byte> data) => terminal.Write(data);

    public void Resize(int columns, int rows)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(columns);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rows);
        terminal.Selection.ClearSelection();
        terminal.Resize(columns, rows);
    }

    public bool HasSelection => terminal.Selection.HasSelection;
    public void StartSelection(int column, int row) => terminal.Selection.StartSelection(column, row);
    public void UpdateSelection(int column, int row) => terminal.Selection.UpdateSelection(column, row);
    public void EndSelection() => terminal.Selection.EndSelection();
    public void ClearSelection() => terminal.Selection.ClearSelection();
    public string GetSelectionText() => terminal.Selection.GetSelectionText();
    public void Paste(string text) => terminal.Paste(text);
    public void Scroll(int lines) => terminal.ScrollLines(lines);
    public string GetCharacterInput(char character, TerminalModifiers modifiers) => terminal.GenerateCharInput(character, ConvertModifiers(modifiers));
    public string GetKeyInput(TerminalKey key, TerminalModifiers modifiers) => terminal.GenerateKeyInput(ConvertKey(key), ConvertModifiers(modifiers));

    public TerminalScreen CaptureScreen()
    {
        var buffer = terminal.Buffer;
        var cells = new TerminalCell[Rows, Columns];
        for (int row = 0; row < Rows; row++)
        {
            var line = buffer.Lines[buffer.YDisp + row];
            if (line is null)
            {
                continue;
            }
            for (int column = 0; column < Columns; column++)
            {
                var cell = line[column];
                var attributes = cell.Attributes;
                TerminalColor foreground = Color(attributes.GetFgColor(), attributes.GetFgColorMode(), DefaultForeground);
                TerminalColor background = Color(attributes.GetBgColor(), attributes.GetBgColorMode(), DefaultBackground);
                if (attributes.IsInverse() ^ terminal.ReverseVideo)
                {
                    (foreground, background) = (background, foreground);
                }
                cells[row, column] = new(cell.Content ?? string.Empty, cell.Width, foreground, background,
                    attributes.IsBold(), attributes.IsItalic(), attributes.IsUnderline(), attributes.IsStrikethrough(), attributes.IsInvisible(),
                    terminal.Selection.IsCellSelected(column, row));
            }
        }
        int cursorRow = buffer.YBase + buffer.Y - buffer.YDisp;
        return new(Columns, Rows, cells, buffer.X, cursorRow, terminal.CursorVisible && cursorRow >= 0 && cursorRow < Rows);
    }

    public void Dispose() => terminal.Dispose();

    private static TerminalColor Color(int value, int mode, TerminalColor fallback)
    {
        if (mode == 1)
        {
            return new((byte)(value >> 16), (byte)(value >> 8), (byte)value);
        }
        if (value >= 256 || value < 0)
        {
            return fallback;
        }
        if (value < 16)
        {
            return BasicColors[value];
        }
        if (value >= 232)
        {
            byte gray = (byte)(8 + (value - 232) * 10);
            return new(gray, gray, gray);
        }
        int index = value - 16;
        static byte Level(int component) => component == 0 ? (byte)0 : (byte)(55 + 40 * component);
        return new(Level(index / 36), Level(index / 6 % 6), Level(index % 6));
    }

    private static KeyModifiers ConvertModifiers(TerminalModifiers modifiers) => (KeyModifiers)(int)modifiers;
    private static Key ConvertKey(TerminalKey key) => key switch
    {
        TerminalKey.Up => Key.UpArrow,
        TerminalKey.Down => Key.DownArrow,
        TerminalKey.Left => Key.LeftArrow,
        TerminalKey.Right => Key.RightArrow,
        _ when Enum.TryParse(key.ToString(), out Key result) && Enum.IsDefined(result) => result,
        _ => throw new ArgumentOutOfRangeException(nameof(key))
    };
}
