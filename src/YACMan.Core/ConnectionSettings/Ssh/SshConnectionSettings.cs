using YACMan.Core.ConnectionTree;

namespace YACMan.Core.ConnectionSettings.Ssh;

public sealed record SshConnectionSettings : SettingsSection
{
    public const int DefaultPort = 22;
    public static SshConnectionSettings Default { get; } = new(DefaultPort);

    public SshConnectionSettings(int port)
    {
        if (port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port), "The port must be between 1 and 65535.");
        }
        Port = port;
    }

    public int Port { get; }
}
