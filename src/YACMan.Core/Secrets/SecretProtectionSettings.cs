using System.Collections.ObjectModel;
using YACMan.Core.ConnectionTree;

namespace YACMan.Core.Secrets;

public sealed record SecretProtectionSettings : SettingsSection
{
    public SecretProtectionSettings(IReadOnlyDictionary<string, ProviderConfiguration> configurations)
    {
        ArgumentNullException.ThrowIfNull(configurations);
        Dictionary<string, ProviderConfiguration> copy = [with(StringComparer.Ordinal)];
        foreach ((string provider, ProviderConfiguration configuration) in configurations)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(provider);
            ArgumentNullException.ThrowIfNull(configuration);
            copy.Add(provider, configuration);
        }
        Configurations = new ReadOnlyDictionary<string, ProviderConfiguration>(copy);
    }

    public IReadOnlyDictionary<string, ProviderConfiguration> Configurations { get; }
    public ProviderConfiguration? GetConfiguration(string providerId) => Configurations.GetValueOrDefault(providerId);
}
