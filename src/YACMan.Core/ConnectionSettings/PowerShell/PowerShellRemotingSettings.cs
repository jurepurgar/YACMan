using YACMan.Core.ConnectionTree;

namespace YACMan.Core.ConnectionSettings.PowerShell;

public sealed record PowerShellRemotingSettings : SettingsSection
{
    public static PowerShellRemotingSettings Default { get; } = new(false, 5985, "Microsoft.PowerShell");

    public PowerShellRemotingSettings(bool useHttps, int port, string configurationName)
    {
        if (port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port), "The port must be between 1 and 65535.");
        }
        ArgumentException.ThrowIfNullOrWhiteSpace(configurationName);
        UseHttps = useHttps;
        Port = port;
        ConfigurationName = configurationName.Trim();
    }

    public bool UseHttps { get; }
    public int Port { get; }
    public string ConfigurationName { get; }
}
