namespace YACMan.Core.ConnectionTree;

public sealed class SettingsOverrides
{
    private readonly Dictionary<Type, SettingsSection> sections = [];

    public static SettingsOverrides Empty { get; } = new();

    public SettingsOverrides(IReadOnlyList<SettingsSection>? sections = null, ProfileSelection? credentials = null)
    {
        if (sections is not null)
        {
            foreach (SettingsSection section in sections)
            {
                ArgumentNullException.ThrowIfNull(section);
                if (!this.sections.TryAdd(section.GetType(), section))
                {
                    throw new ArgumentException($"Duplicate settings section: {section.GetType().FullName}.", nameof(sections));
                }
            }
        }
        Sections = Array.AsReadOnly(this.sections.Values.ToArray());
        Credentials = credentials;
    }

    public IReadOnlyList<SettingsSection> Sections { get; }
    public ProfileSelection? Credentials { get; }

    public TSection? GetSection<TSection>() where TSection : SettingsSection
    {
        return sections.TryGetValue(typeof(TSection), out SettingsSection? section) && section is TSection typed
            ? typed : null;
    }
}
