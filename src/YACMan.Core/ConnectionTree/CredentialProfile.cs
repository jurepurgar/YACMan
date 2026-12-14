using System.Text.Json.Serialization;
using YACMan.Core.Secrets;

namespace YACMan.Core.ConnectionTree;

public sealed class CredentialProfile
{
    public CredentialProfile(Guid id, string name, SecretReference? secret = null, LapsSettings? laps = null)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("A profile ID is required.", nameof(id));
        }
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (laps is not null && laps.UseCurrentAccount == (secret is not null))
        {
            throw new ArgumentException("LAPS must use either the current account or a lookup credential.");
        }

        Id = id;
        Name = name;
        Secret = secret;
        Laps = laps;
    }

    public Guid Id { get; }
    public string Name { get; }
    public SecretReference? Secret { get; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LapsSettings? Laps { get; }

    internal static IReadOnlyList<CredentialProfile> CopyAndValidate(IEnumerable<CredentialProfile>? profiles)
    {
        CredentialProfile[] copy = profiles?.ToArray() ?? [];
        HashSet<Guid> ids = [];
        foreach (CredentialProfile profile in copy)
        {
            if (profile is null || !ids.Add(profile.Id))
            {
                throw new ArgumentException("Profiles cannot be null or have duplicate IDs.", nameof(profiles));
            }
        }
        return Array.AsReadOnly(copy);
    }
}

public sealed record ProfileReference
{
    public ProfileReference(Guid profileId, Guid? fileId = null)
    {
        if (profileId == Guid.Empty || fileId == Guid.Empty)
        {
            throw new ArgumentException("Profile and file IDs cannot be empty.");
        }
        ProfileId = profileId;
        FileId = fileId;
    }

    public Guid ProfileId { get; }
    public Guid? FileId { get; }
}

public sealed record LapsSettings
{
    public LapsSettings(string domain, bool useCurrentAccount)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(domain);
        Domain = domain;
        UseCurrentAccount = useCurrentAccount;
    }

    public string Domain { get; }
    public bool UseCurrentAccount { get; }
}

// A null selection inherits; an empty selection explicitly disables credentials.
public sealed record ProfileSelection
{
    public ProfileSelection(ProfileReference? reference, SecretReference? directSecret = null, LapsSettings? laps = null)
    {
        if (reference is not null && (directSecret is not null || laps is not null))
        {
            throw new ArgumentException("A profile cannot be combined with direct credentials or LAPS settings.");
        }

        if (laps is not null && (laps.UseCurrentAccount == (directSecret is not null)))
        {
            throw new ArgumentException("LAPS must use either the current account or a lookup credential.");
        }

        Reference = reference;
        DirectSecret = directSecret;
        Laps = laps;
    }

    public ProfileReference? Reference { get; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SecretReference? DirectSecret { get; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LapsSettings? Laps { get; }
}
