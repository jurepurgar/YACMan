using SkiaSharp;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

namespace TerminalView;

public sealed partial class TerminalControl : Control
{
    private readonly ITerminalEngine engine;
    private readonly SKTypeface typeface;
    private readonly SKFont terminalFont;
    private readonly int uiThreadId = Environment.CurrentManagedThreadId;
    private readonly Action<string> writeClipboard;
    private readonly Func<string> readClipboard;
    private Point? selectionAnchor;
    private Point selectionAnchorLocation;
    private bool draggingSelection;
    private float cellWidth;
    private float cellHeight;
    private float baseline;

    public TerminalControl() : this(new XTermEngine()) { }

    public TerminalControl(ITerminalEngine engine) : this(engine, Clipboard.SetText, Clipboard.GetText) { }

    internal TerminalControl(ITerminalEngine engine, Action<string> writeClipboard, Func<string> readClipboard)
    {
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
        this.writeClipboard = writeClipboard ?? throw new ArgumentNullException(nameof(writeClipboard));
        this.readClipboard = readClipboard ?? throw new ArgumentNullException(nameof(readClipboard));
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        BackColor = Color.Black;
        typeface = SKTypeface.FromFamilyName("Consolas") ?? SKTypeface.Default;
        terminalFont = new SKFont(typeface, 16);
        UpdateCellMetrics();
        engine.DataToSend += EngineDataToSend;
    }

    public event EventHandler<string>? DataToSend;
    public event EventHandler? TerminalSizeChanged;
    public int Columns => engine.Columns;
    public int Rows => engine.Rows;

    public void Write(ReadOnlySpan<byte> data)
    {
        EnsureUiThread();
        engine.Write(data);
        Invalidate();
    }

    public void Write(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Write(Encoding.UTF8.GetBytes(text));
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (engine is null || cellWidth <= 0 || cellHeight <= 0)
        {
            return;
        }
        int columns = Math.Max(1, (int)(ClientSize.Width / cellWidth));
        int rows = Math.Max(1, (int)(ClientSize.Height / cellHeight));
        if (columns != engine.Columns || rows != engine.Rows)
        {
            selectionAnchor = null;
            draggingSelection = false;
            engine.Resize(columns, rows);
            TerminalSizeChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        UpdateCellMetrics();
        OnResize(EventArgs.Empty);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (ClientSize.Width <= 0 || ClientSize.Height <= 0)
        {
            return;
        }
        using var bitmap = new SKBitmap(new SKImageInfo(ClientSize.Width, ClientSize.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bitmap);
        using var paint = new SKPaint { IsAntialias = true };
        canvas.Clear(SKColors.Black);
        TerminalScreen screen = engine.CaptureScreen();
        for (int row = 0; row < screen.Rows; row++)
        {
            for (int col = 0; col < screen.Columns; col++)
            {
                TerminalCell cell = screen.Cells[row, col];
                float x = col * cellWidth;
                float y = row * cellHeight;
                paint.Color = cell.Selected ? new SKColor(65, 95, 140) : ToSkColor(cell.Background);
                canvas.DrawRect(x, y, cellWidth, cellHeight, paint);
            }
        }
        for (int row = 0; row < screen.Rows; row++)
        {
            for (int col = 0; col < screen.Columns; col++)
            {
                TerminalCell cell = screen.Cells[row, col];
                float x = col * cellWidth;
                float y = row * cellHeight;
                if (cell.Width == 0 || cell.Invisible || string.IsNullOrEmpty(cell.Text))
                {
                    continue;
                }
                paint.Color = cell.Selected ? SKColors.White : ToSkColor(cell.Foreground);
                canvas.Save();
                canvas.ClipRect(new SKRect(x, y, x + Math.Max(1, cell.Width) * cellWidth, y + cellHeight));
                canvas.DrawText(cell.Text, x, y + baseline, SKTextAlign.Left, terminalFont, paint);
                if (cell.Underline)
                {
                    canvas.DrawLine(x, y + cellHeight - 2, x + cellWidth * cell.Width, y + cellHeight - 2, paint);
                }
                if (cell.StrikeThrough)
                {
                    canvas.DrawLine(x, y + cellHeight / 2, x + cellWidth * cell.Width, y + cellHeight / 2, paint);
                }
                canvas.Restore();
            }
        }
        if (Focused && screen.CursorVisible && screen.CursorColumn >= 0 && screen.CursorColumn < screen.Columns)
        {
            paint.Color = SKColors.White;
            canvas.DrawRect(screen.CursorColumn * cellWidth, (screen.CursorRow + 1) * cellHeight - 2, cellWidth, 2, paint);
        }
        canvas.Flush();
        using var image = new Bitmap(bitmap.Width, bitmap.Height, bitmap.RowBytes, PixelFormat.Format32bppPArgb, bitmap.GetPixels());
        e.Graphics.DrawImageUnscaled(image, 0, 0);
    }

    protected override bool IsInputKey(Keys keyData) => (keyData & Keys.KeyCode) switch
    {
        Keys.Up or Keys.Down or Keys.Left or Keys.Right or Keys.Tab or Keys.Home or Keys.End or Keys.PageUp or Keys.PageDown => true,
        _ => base.IsInputKey(keyData)
    };

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.Shift | Keys.C))
        {
            CopySelection();
            return true;
        }
        if (keyData == (Keys.Control | Keys.Shift | Keys.V))
        {
            PasteClipboard();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        TerminalKey? key = e.KeyCode switch
        {
            Keys.Enter => TerminalKey.Enter,
            Keys.Tab => TerminalKey.Tab,
            Keys.Back => TerminalKey.Backspace,
            Keys.Escape => TerminalKey.Escape,
            Keys.Up => TerminalKey.Up,
            Keys.Down => TerminalKey.Down,
            Keys.Left => TerminalKey.Left,
            Keys.Right => TerminalKey.Right,
            Keys.Home => TerminalKey.Home,
            Keys.End => TerminalKey.End,
            Keys.PageUp => TerminalKey.PageUp,
            Keys.PageDown => TerminalKey.PageDown,
            Keys.Insert => TerminalKey.Insert,
            Keys.Delete => TerminalKey.Delete,
            >= Keys.F1 and <= Keys.F12 => TerminalKey.F1 + (e.KeyCode - Keys.F1),
            _ => null
        };
        if (key is not null)
        {
            Send(engine.GetKeyInput(key.Value, Modifiers(e.Modifiers)));
            e.Handled = true;
            e.SuppressKeyPress = true;
        }
    }

    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        base.OnKeyPress(e);
        TerminalModifiers modifiers = Modifiers(ModifierKeys);
        if (!char.IsControl(e.KeyChar) && (modifiers & (TerminalModifiers.Control | TerminalModifiers.Alt)) == (TerminalModifiers.Control | TerminalModifiers.Alt)
            && GetKeyState((int)Keys.RMenu) < 0)
        {
            modifiers &= ~(TerminalModifiers.Control | TerminalModifiers.Alt);
        }
        Send(engine.GetCharacterInput(e.KeyChar, modifiers));
        e.Handled = true;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.Button == MouseButtons.Left)
        {
            engine.ClearSelection();
            selectionAnchor = CellAt(e.Location);
            selectionAnchorLocation = e.Location;
            draggingSelection = false;
            Capture = true;
            Invalidate();
        }
        else if (e.Button == MouseButtons.Right)
        {
            if (engine.HasSelection)
            {
                if (CopySelection())
                {
                    engine.ClearSelection();
                    Invalidate();
                }
            }
            else
            {
                PasteClipboard();
            }
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (selectionAnchor is Point anchor && (e.Button & MouseButtons.Left) != 0)
        {
            Point current = CellAt(e.Location);
            if (!draggingSelection && (current != anchor || e.Location != selectionAnchorLocation))
            {
                engine.StartSelection(anchor.X, anchor.Y);
                draggingSelection = true;
            }
            if (draggingSelection)
            {
                engine.UpdateSelection(current.X, current.Y);
                Invalidate();
            }
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left && selectionAnchor is not null)
        {
            if (draggingSelection)
            {
                Point current = CellAt(e.Location);
                engine.UpdateSelection(current.X, current.Y);
                engine.EndSelection();
                Invalidate();
            }
            selectionAnchor = null;
            draggingSelection = false;
            Capture = false;
        }
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture && selectionAnchor is not null)
        {
            if (draggingSelection)
            {
                engine.EndSelection();
            }
            selectionAnchor = null;
            draggingSelection = false;
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        engine.Scroll(-Math.Sign(e.Delta) * 3);
        if (draggingSelection)
        {
            Point current = CellAt(e.Location);
            engine.UpdateSelection(current.X, current.Y);
        }
        Invalidate();
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            engine.DataToSend -= EngineDataToSend;
            engine.Dispose();
            terminalFont.Dispose();
            typeface.Dispose();
        }
        base.Dispose(disposing);
    }

    private Point CellAt(Point location) => new(
        Math.Clamp((int)(location.X / cellWidth), 0, engine.Columns - 1),
        Math.Clamp((int)(location.Y / cellHeight), 0, engine.Rows - 1));

    private bool CopySelection()
    {
        if (!engine.HasSelection)
        {
            return false;
        }
        string text = engine.GetSelectionText();
        if (text.Length == 0)
        {
            return false;
        }
        try
        {
            writeClipboard(text.Replace("\r\n", "\n").Replace("\n", "\r\n"));
            return true;
        }
        catch (ExternalException ex)
        {
            MessageBox.Show(this, $"Could not copy to the clipboard: {ex.Message}", "Clipboard error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    private void PasteClipboard()
    {
        try
        {
            string text = readClipboard();
            if (text.Length > 0)
            {
                engine.Paste(text);
            }
        }
        catch (ExternalException ex)
        {
            MessageBox.Show(this, $"Could not read the clipboard: {ex.Message}", "Clipboard error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void EngineDataToSend(object? sender, string data) => Send(data);
    private void Send(string data)
    {
        if (data.Length > 0)
        {
            DataToSend?.Invoke(this, data);
        }
    }
    private void EnsureUiThread()
    {
        if (Environment.CurrentManagedThreadId != uiThreadId)
        {
            throw new InvalidOperationException("TerminalControl must be accessed on its UI thread.");
        }
    }
    private void UpdateCellMetrics()
    {
        terminalFont.Size = 16f * DeviceDpi / 96f;
        cellWidth = MathF.Ceiling(terminalFont.MeasureText("M"));
        var metrics = terminalFont.Metrics;
        cellHeight = MathF.Ceiling(metrics.Descent - metrics.Ascent + metrics.Leading);
        baseline = -metrics.Ascent;
    }
    [LibraryImport("user32.dll")]
    private static partial short GetKeyState(int key);

    private static SKColor ToSkColor(TerminalColor color) => new(color.Red, color.Green, color.Blue);
    private static TerminalModifiers Modifiers(Keys keys)
    {
        TerminalModifiers result = TerminalModifiers.None;
        if ((keys & Keys.Shift) != 0) { result |= TerminalModifiers.Shift; }
        if ((keys & Keys.Alt) != 0) { result |= TerminalModifiers.Alt; }
        if ((keys & Keys.Control) != 0) { result |= TerminalModifiers.Control; }
        return result;
    }
}
