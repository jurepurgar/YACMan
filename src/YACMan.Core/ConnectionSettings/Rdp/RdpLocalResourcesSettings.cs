using YACMan.Core.ConnectionTree;

namespace YACMan.Core.ConnectionSettings.Rdp;

public enum RdpSoundPlayback { Local, Remote, DoNotPlay }
public enum RdpKeyboardCombinations { Local, Remote, FullScreenOnly }
public enum RdpDriveRedirection { None, All, Selected }

public sealed record RdpLocalResourcesSettings : SettingsSection
{
    public static RdpLocalResourcesSettings Default { get; } = new(
        RdpSoundPlayback.Local, false, RdpKeyboardCombinations.FullScreenOnly,
        true, false, false, false, false, false, RdpDriveRedirection.None);

    public RdpLocalResourcesSettings(RdpSoundPlayback soundPlayback, bool recordAudio,
        RdpKeyboardCombinations keyboardCombinations, bool clipboard, bool smartCards, bool webAuthn,
        bool ports, bool location, bool printers, RdpDriveRedirection drives, IReadOnlyList<string>? selectedDrives = null)
    {
        if (!Enum.IsDefined(soundPlayback))
        {
            throw new ArgumentOutOfRangeException(nameof(soundPlayback));
        }

        if (!Enum.IsDefined(keyboardCombinations))
        {
            throw new ArgumentOutOfRangeException(nameof(keyboardCombinations));
        }

        if (!Enum.IsDefined(drives))
        {
            throw new ArgumentOutOfRangeException(nameof(drives));
        }

        string[] copy = selectedDrives?.ToArray() ?? [];
        if (Array.Exists(copy, string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException("Drive identifiers cannot be empty.", nameof(selectedDrives));
        }
        if (drives != RdpDriveRedirection.Selected && copy.Length != 0)
        {
            throw new ArgumentException("Selected drives require selected drive redirection.", nameof(selectedDrives));
        }
        SoundPlayback = soundPlayback;
        RecordAudio = recordAudio;
        KeyboardCombinations = keyboardCombinations;
        Clipboard = clipboard;
        SmartCards = smartCards;
        WebAuthn = webAuthn;
        Ports = ports;
        Location = location;
        Printers = printers;
        Drives = drives;
        SelectedDrives = Array.AsReadOnly(copy);
    }

    public RdpSoundPlayback SoundPlayback { get; }
    public bool RecordAudio { get; }
    public RdpKeyboardCombinations KeyboardCombinations { get; }
    public bool Clipboard { get; }
    public bool SmartCards { get; }
    public bool WebAuthn { get; }
    public bool Ports { get; }
    public bool Location { get; }
    public bool Printers { get; }
    public RdpDriveRedirection Drives { get; }
    public IReadOnlyList<string> SelectedDrives { get; }
}
