namespace YACMan.Core.ConnectionTree;

// Concrete settings sections must be immutable and must not contain plaintext secrets.
public abstract record SettingsSection
{
    public virtual IEnumerable<ProfileReference> ProfileReferences => [];
}
