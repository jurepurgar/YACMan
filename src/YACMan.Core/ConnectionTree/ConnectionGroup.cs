namespace YACMan.Core.ConnectionTree;

public sealed class ConnectionGroup
{
    public ConnectionGroup(Guid id, string name, IReadOnlyList<ConnectionEntry> entries, SettingsOverrides? overrides = null)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("A group ID is required.", nameof(id));
        }
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(entries);
        ConnectionEntry[] copy = [.. entries];
        if (Array.Exists(copy, static entry => entry is null))
        {
            throw new ArgumentException("A group cannot contain a null entry.", nameof(entries));
        }
        Id = id;
        Name = name;
        Entries = Array.AsReadOnly(copy);
        Overrides = overrides ?? SettingsOverrides.Empty;
    }

    public Guid Id { get; }
    public string Name { get; }
    public IReadOnlyList<ConnectionEntry> Entries { get; }
    public SettingsOverrides Overrides { get; }
}
