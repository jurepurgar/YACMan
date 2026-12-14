using System.Text.Json.Serialization;

namespace YACMan.Core.ConnectionTree;

public enum GroupColor { Red, Orange, Yellow, Green, Blue, Purple, Teal, Cyan, Pink, Brown, Olive, Indigo }

public sealed class ConnectionGroup
{
    public ConnectionGroup(Guid id, string name, IReadOnlyList<ConnectionEntry> entries, SettingsOverrides? overrides = null, GroupColor? color = null, IReadOnlyList<ConnectionGroup>? groups = null)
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
        ConnectionGroup[] groupCopy = groups is null ? [] : [.. groups];
        if (Array.Exists(groupCopy, static group => group is null))
        {
            throw new ArgumentException("A group cannot contain a null group.", nameof(groups));
        }
        if (copy.Length != 0 && groupCopy.Length != 0)
        {
            throw new ArgumentException("A group cannot contain both groups and entries.", nameof(groups));
        }
        if (color is { } value && !Enum.IsDefined(value))
        {
            throw new ArgumentOutOfRangeException(nameof(color));
        }
        Id = id;
        Name = name;
        Entries = Array.AsReadOnly(copy);
        Groups = Array.AsReadOnly(groupCopy);
        Overrides = overrides ?? SettingsOverrides.Empty;
        Color = color;
    }

    public Guid Id { get; }
    public string Name { get; }
    public IReadOnlyList<ConnectionEntry> Entries { get; }
    public IReadOnlyList<ConnectionGroup> Groups { get; }
    public SettingsOverrides Overrides { get; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public GroupColor? Color { get; }
}
