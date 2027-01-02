using System.Reflection;
using System.Text.RegularExpressions;

namespace YACMan.App;

internal static class ReleaseNotes
{
    public static Version CurrentVersion { get; } = GetCurrentVersion();

    private static Version GetCurrentVersion()
    {
        Assembly assembly = typeof(ReleaseNotes).Assembly;
        string? version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0];
        return Version.Parse(version ?? throw new InvalidOperationException("The application version is unavailable."));
    }

    public static bool IsNewVersion(string? lastVersion, Version currentVersion) =>
        lastVersion is null || Version.Parse(lastVersion) < currentVersion;

    public static bool ShouldShow(string? lastVersion, Version currentVersion, bool hadApplicationState, bool suppressed) =>
        hadApplicationState && !suppressed && IsNewVersion(lastVersion, currentVersion);

    public static string Read()
    {
        using Stream stream = typeof(ReleaseNotes).Assembly.GetManifestResourceStream("YACMan.App.ReleaseNotes.md")
            ?? throw new InvalidOperationException("The embedded release notes are missing.");
        using StreamReader reader = new(stream);
        return Format(reader.ReadToEnd());
    }

    internal static string Format(string markdown)
    {
        List<string> lines = [];
        bool inDownloadSection = false;
        using StringReader reader = new(markdown);
        while (reader.ReadLine() is { } line)
        {
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                inDownloadSection = string.Equals(line.Trim(), "## Download", StringComparison.OrdinalIgnoreCase);
            }
            if (inDownloadSection)
            {
                continue;
            }
            string text = Regex.Replace(line, @"\[([^\]]+)\]\(([^)]+)\)", "$1 ($2)");
            text = Regex.Replace(text, @"^#{1,6} ", "");
            text = text.Replace("**", "", StringComparison.Ordinal).Replace("`", "", StringComparison.Ordinal);
            lines.Add(text);
        }
        return string.Join(Environment.NewLine, lines).Trim();
    }
}
