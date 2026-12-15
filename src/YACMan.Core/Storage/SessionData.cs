namespace YACMan.Core.Storage;

public sealed class SessionData
{
    public SessionData(IEnumerable<RememberedConnection> connections, WindowPlacement? mainWindow = null, int? treeWidth = null)
    {
        ArgumentNullException.ThrowIfNull(connections);
        if (treeWidth is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(treeWidth), "Tree width must be positive.");
        }
        RememberedConnection[] items = connections.ToArray();
        if (items.Any(item => item is null) || items.Distinct().Count() != items.Length)
        {
            throw new ArgumentException("Remembered connections cannot be null or duplicated.", nameof(connections));
        }
        Connections = Array.AsReadOnly(items);
        MainWindow = mainWindow;
        TreeWidth = treeWidth;
    }

    public IReadOnlyList<RememberedConnection> Connections { get; }
    public WindowPlacement? MainWindow { get; }
    public int? TreeWidth { get; }
}

public sealed record WindowPlacement
{
    public WindowPlacement(int x, int y, int width, int height, bool maximized)
    {
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "Window dimensions must be positive.");
        }
        X = x;
        Y = y;
        Width = width;
        Height = height;
        Maximized = maximized;
    }

    public int X { get; }
    public int Y { get; }
    public int Width { get; }
    public int Height { get; }
    public bool Maximized { get; }
}
