using System.Text.Json.Serialization;

namespace YACMan.Core.ConnectionTree;

public enum GroupColor { Red, Orange, Yellow, Green, Blue, Purple, Teal, Cyan, Pink, Brown, Olive, Indigo }

public sealed class ConnectionGroup
{
    public ConnectionGroup(Guid id, string name, IReadOnlyList<ConnectionEntry> entries, SettingsOverrides? overrides = null, GroupColor? color = null)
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
        if (color is { } value && !Enum.IsDefined(value))
        {
            throw new ArgumentOutOfRangeException(nameof(color));
        }
        Id = id;
        Name = name;
        Entries = Array.AsReadOnly(copy);
        Overrides = overrides ?? SettingsOverrides.Empty;
        Color = color;
    }

    public Guid Id { get; }
    public string Name { get; }
    public IReadOnlyList<ConnectionEntry> Entries { get; }
    public SettingsOverrides Overrides { get; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public GroupColor? Color { get; }
}
