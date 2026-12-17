namespace YACMan.Core.ConnectionTree;

public enum ServerSortOrder { Name, Status }

public static class ServerOrdering
{
    public static IEnumerable<ConnectionEntry> Order(IEnumerable<ConnectionEntry> entries, ServerSortOrder sortOrder,
        Func<ConnectionEntry, bool> isConnected)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(isConnected);
        return sortOrder switch
        {
            ServerSortOrder.Name => entries.OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase),
            ServerSortOrder.Status => entries.OrderByDescending(isConnected).ThenBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase),
            _ => throw new ArgumentOutOfRangeException(nameof(sortOrder))
        };
    }
}
