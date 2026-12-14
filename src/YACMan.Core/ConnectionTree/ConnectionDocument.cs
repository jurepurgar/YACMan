namespace YACMan.Core.ConnectionTree;

public sealed class ConnectionDocument
{
    internal readonly Dictionary<Guid, ConnectionGroup> GroupsById = [];
    internal readonly Dictionary<Guid, (ConnectionEntry Entry, ConnectionGroup Group)> EntriesById = [];

    public ConnectionDocument(Guid id, string name, IEnumerable<ConnectionGroup> groups,
        SettingsOverrides? overrides = null, IEnumerable<CredentialProfile>? profiles = null)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("A file ID is required.", nameof(id));
        }
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(groups);
        ConnectionGroup[] groupArray = [.. groups];
        if (Array.Exists(groupArray, static group => group is null))
        {
            throw new ArgumentException("A file cannot contain a null group.", nameof(groups));
        }
        Id = id;
        Name = name;
        Overrides = overrides ?? SettingsOverrides.Empty;
        Groups = Array.AsReadOnly(groupArray);
        Profiles = CredentialProfile.CopyAndValidate(profiles);
        ValidateCredentialScope(Overrides, id);

        HashSet<Guid> ids = [id];
        foreach (ConnectionGroup group in groupArray)
        {
            ValidateCredentialScope(group.Overrides, id);
            if (!ids.Add(group.Id))
            {
                throw new ArgumentException($"Duplicate ID: {group.Id}.", nameof(groups));
            }
            GroupsById.Add(group.Id, group);
            foreach (ConnectionEntry entry in group.Entries)
            {
                ValidateCredentialScope(entry.Overrides, id);
                if (!ids.Add(entry.Id))
                {
                    throw new ArgumentException($"Duplicate ID: {entry.Id}.", nameof(groups));
                }
                EntriesById.Add(entry.Id, (entry, group));
            }
        }
    }

    private static void ValidateCredentialScope(SettingsOverrides overrides, Guid fileId)
    {
        if (overrides.Credentials?.DirectSecret is { } secret && secret.FileId != fileId)
        {
            throw new ArgumentException("Direct credentials must belong to their connection file.", nameof(overrides));
        }
    }

    public Guid Id { get; }
    public string Name { get; }
    public SettingsOverrides Overrides { get; }
    public IReadOnlyList<ConnectionGroup> Groups { get; }
    public IReadOnlyList<CredentialProfile> Profiles { get; }
}
