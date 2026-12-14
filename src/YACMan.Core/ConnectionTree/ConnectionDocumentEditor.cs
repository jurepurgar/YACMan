namespace YACMan.Core.ConnectionTree;

public static class ConnectionDocumentEditor
{
    public static ConnectionDocument EditFileSettings(ConnectionDocument document, SettingsOverrides overrides)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(overrides);
        return ReferenceEquals(document.Overrides, overrides)
            ? document : new(document.Id, document.Name, document.Groups, overrides, document.Profiles);
    }

    public static ConnectionDocument AddGroup(ConnectionDocument document, ConnectionGroup group)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(group);
        return Copy(document, [.. document.Groups, group]);
    }

    public static ConnectionDocument RenameGroup(ConnectionDocument document, Guid groupId, string name) =>
        UpdateGroup(document, groupId, group => new(group.Id, name, group.Entries, group.Overrides, group.Color));

    public static ConnectionDocument EditGroup(ConnectionDocument document, Guid groupId, string name, SettingsOverrides overrides)
    {
        ArgumentNullException.ThrowIfNull(document);
        return EditGroup(document, groupId, name, overrides, FindGroup(document, groupId).Color);
    }

    public static ConnectionDocument EditGroup(ConnectionDocument document, Guid groupId, string name, SettingsOverrides overrides, GroupColor? color)
    {
        ArgumentNullException.ThrowIfNull(overrides);
        return UpdateGroup(document, groupId, group =>
            group.Name == name && ReferenceEquals(group.Overrides, overrides) && group.Color == color
                ? group : new(group.Id, name, group.Entries, overrides, color));
    }

    public static ConnectionDocument DeleteGroup(ConnectionDocument document, Guid groupId)
    {
        ArgumentNullException.ThrowIfNull(document);
        _ = FindGroup(document, groupId);
        return Copy(document, document.Groups.Where(group => group.Id != groupId));
    }

    public static ConnectionDocument AddEntry(ConnectionDocument document, Guid groupId, ConnectionEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return UpdateGroup(document, groupId, group => new(group.Id, group.Name, [.. group.Entries, entry], group.Overrides, group.Color));
    }

    public static ConnectionDocument EditEntry(ConnectionDocument document, Guid groupId, Guid entryId,
        string name, ConnectionType type, string host) => UpdateGroup(document, groupId, group =>
    {
        ConnectionEntry original = FindEntry(group, entryId);
        if (original.Name == name && original.ConnectionType == type && original.Host == host)
        {
            return group;
        }

        ConnectionEntry updated = new(original.Id, name, type, host, original.Overrides, original.Notes);
        return new(group.Id, group.Name, [.. group.Entries.Select(entry => entry.Id == entryId ? updated : entry)], group.Overrides, group.Color);
    });

    public static ConnectionDocument EditEntry(ConnectionDocument document, Guid groupId, Guid entryId,
        string name, string host, SettingsOverrides overrides)
    {
        ArgumentNullException.ThrowIfNull(overrides);
        return UpdateGroup(document, groupId, group =>
        {
            ConnectionEntry original = FindEntry(group, entryId);
            if (original.Name == name && original.Host == host && ReferenceEquals(original.Overrides, overrides))
            {
                return group;
            }

            ConnectionEntry updated = new(original.Id, name, original.ConnectionType, host, overrides, original.Notes);
            return new(group.Id, group.Name, [.. group.Entries.Select(entry => entry.Id == entryId ? updated : entry)], group.Overrides, group.Color);
        });
    }

    public static ConnectionDocument DeleteEntry(ConnectionDocument document, Guid groupId, Guid entryId) =>
        UpdateGroup(document, groupId, group =>
        {
            _ = FindEntry(group, entryId);
            return new(group.Id, group.Name, [.. group.Entries.Where(entry => entry.Id != entryId)], group.Overrides, group.Color);
        });

    private static ConnectionDocument UpdateGroup(ConnectionDocument document, Guid groupId, Func<ConnectionGroup, ConnectionGroup> update)
    {
        ArgumentNullException.ThrowIfNull(document);
        ConnectionGroup original = FindGroup(document, groupId);
        ConnectionGroup updated = update(original);
        if (ReferenceEquals(original, updated))
        {
            return document;
        }

        return Copy(document, document.Groups.Select(group => group.Id == groupId ? updated : group));
    }

    private static ConnectionGroup FindGroup(ConnectionDocument document, Guid groupId) =>
        document.Groups.FirstOrDefault(group => group.Id == groupId) ?? throw new KeyNotFoundException("The group is not in this file.");

    private static ConnectionEntry FindEntry(ConnectionGroup group, Guid entryId) =>
        group.Entries.FirstOrDefault(entry => entry.Id == entryId) ?? throw new KeyNotFoundException("The server is not in this group.");

    private static ConnectionDocument Copy(ConnectionDocument document, IEnumerable<ConnectionGroup> groups) =>
        new(document.Id, document.Name, groups, document.Overrides, document.Profiles);
}
