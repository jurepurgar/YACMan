using YACMan.Core.ConnectionTree;

namespace YACMan.Core.ConnectionSettings.Rdp;

public sealed record RdpConnectionSettings : SettingsSection
{
    public const int DefaultPort = 3389;
    public static RdpConnectionSettings Default { get; } = new(DefaultPort);

    public RdpConnectionSettings(int port, string? startProgram = null, string? workingDirectory = null,
        string? loadBalanceInfo = null, bool connectToAdministerServer = false)
    {
        if (port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port), "The port must be between 1 and 65535.");
        }
        Port = port;
        StartProgram = startProgram;
        WorkingDirectory = workingDirectory;
        LoadBalanceInfo = loadBalanceInfo;
        ConnectToAdministerServer = connectToAdministerServer;
    }

    public int Port { get; }
    public string? StartProgram { get; }
    public string? WorkingDirectory { get; }
    public string? LoadBalanceInfo { get; }
    public bool ConnectToAdministerServer { get; }
}
