using MSTSCLib;
using YACMan.Core.ConnectionSettings.Rdp;

namespace YACMan.Rdp;

internal static class RdpLocalResources
{
    private static string WebAuthnPluginPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "webauthn.dll");

    public static bool IsWebAuthnPluginAvailable() => File.Exists(WebAuthnPluginPath);

    public static void EnableWebAuthn(IMsRdpClient9 client) => client.AdvancedSettings.PluginDlls = WebAuthnPluginPath;

    public static void Apply(IMsRdpClient9 client, RdpLocalResourcesSettings resources)
    {
        client.AdvancedSettings6.AudioRedirectionMode = resources.SoundPlayback switch
        {
            RdpSoundPlayback.Local => 0,
            RdpSoundPlayback.Remote => 1,
            RdpSoundPlayback.DoNotPlay => 2,
            _ => throw new ArgumentOutOfRangeException(nameof(resources))
        };
        client.AdvancedSettings8.AudioCaptureRedirectionMode = resources.RecordAudio;
        client.SecuredSettings2.KeyboardHookMode = resources.KeyboardCombinations switch
        {
            RdpKeyboardCombinations.Local => 0,
            RdpKeyboardCombinations.Remote => 1,
            RdpKeyboardCombinations.FullScreenOnly => 2,
            _ => throw new ArgumentOutOfRangeException(nameof(resources))
        };
        client.AdvancedSettings6.RedirectClipboard = resources.Clipboard;
        client.AdvancedSettings2.RedirectSmartCards = resources.SmartCards;
        client.AdvancedSettings2.RedirectPorts = resources.Ports;
        client.AdvancedSettings2.RedirectPrinters = resources.Printers;

        IMsRdpExtendedSettings extended = client as IMsRdpExtendedSettings
            ?? throw new NotSupportedException("The RDP client cannot configure location redirection.");
        extended.set_Property("EnableLocationRedirection", resources.Location);
        ConfigureDrives(client, resources);
    }

    private static void ConfigureDrives(IMsRdpClient9 client, RdpLocalResourcesSettings resources)
    {
        IMsRdpClientNonScriptable3 settings = client as IMsRdpClientNonScriptable3
            ?? throw new NotSupportedException("The RDP client cannot configure drive redirection.");
        bool all = resources.Drives == RdpDriveRedirection.All;
        client.AdvancedSettings2.RedirectDrives = resources.Drives != RdpDriveRedirection.None;
        settings.RedirectDynamicDrives = all;
        IMsRdpDriveCollection drives = settings.DriveCollection;
        drives.RescanDrives(all);

        HashSet<string> remaining = new(resources.SelectedDrives.Select(NormalizeDriveName), StringComparer.OrdinalIgnoreCase);
        for (uint index = 0; index < drives.DriveCount; index++)
        {
            IMsRdpDrive drive = drives.get_DriveByIndex(index);
            bool selected = resources.Drives == RdpDriveRedirection.Selected && remaining.Remove(NormalizeDriveName(drive.Name));
            drive.RedirectionState = all || selected;
        }

        if (remaining.Count != 0)
        {
            throw new InvalidOperationException($"The following selected drives are not available: {string.Join(", ", remaining)}.");
        }
    }

    private static string NormalizeDriveName(string name) => name.Trim().TrimEnd('\0').TrimEnd('\\');
}
