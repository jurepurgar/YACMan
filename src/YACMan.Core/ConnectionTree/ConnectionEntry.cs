namespace YACMan.Core.ConnectionTree;

public enum ConnectionType { Rdp, Ssh }

public sealed class ConnectionEntry
{
    public ConnectionEntry(Guid id, string name, ConnectionType connectionType, string host,
        SettingsOverrides? overrides = null, string? notes = null)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("An entry ID is required.", nameof(id));
        }
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        if (!Enum.IsDefined(connectionType))
        {
            throw new ArgumentOutOfRangeException(nameof(connectionType));
        }
        Id = id;
        Name = name;
        ConnectionType = connectionType;
        Host = host;
        Overrides = overrides ?? SettingsOverrides.Empty;
        Notes = notes;
    }

    public Guid Id { get; }
    public string Name { get; }
    public ConnectionType ConnectionType { get; }
    public string Host { get; }
    public SettingsOverrides Overrides { get; }
    public string? Notes { get; }
}
