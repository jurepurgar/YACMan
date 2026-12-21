using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace YACMan.App.Updates;

internal sealed class UpdateService
{
    private const string Repository = "jurepurgar/YACMan";
    private static readonly HttpClient UpdateClient = new() { Timeout = TimeSpan.FromSeconds(15) };
    private static readonly Uri LatestRelease = new($"https://api.github.com/repos/{Repository}/releases/latest");
    private const string ReleasePagePrefix = $"/{Repository}/releases/tag/";
    private readonly Form owner;
    private readonly Func<bool> isShuttingDown;
    private bool checkingForUpdates;

    public UpdateService(Form owner, Func<bool> isShuttingDown)
    {
        this.owner = owner;
        this.isShuttingDown = isShuttingDown;
    }

    public event Action<bool>? CheckingChanged;

    public async Task CheckForUpdatesAsync(bool manual)
    {
        if (checkingForUpdates)
        {
            return;
        }
        checkingForUpdates = true;
        CheckingChanged?.Invoke(true);
        bool reportErrors = manual;
        try
        {
            if (PackageOrigin.IsMicrosoftStore())
            {
                if (manual)
                {
                    MessageBox.Show(owner, "YACMan was installed from Microsoft Store. Use Microsoft Store to check for updates.",
                        "Check for updates", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                return;
            }

            Assembly assembly = typeof(UpdateService).Assembly;
            string version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                ?? assembly.GetName().Version?.ToString(3)
                ?? throw new InvalidOperationException("The installed version is unavailable.");
            AvailableRelease? release = await CheckReleaseAsync(UpdateClient, version);
            if (IsUnavailable())
            {
                return;
            }
            if (release is null)
            {
                if (manual)
                {
                    MessageBox.Show(owner, "You have the latest release of YACMan.", "Check for updates",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                return;
            }
            if (MessageBox.Show(owner, $"YACMan {release.Version} is available. Open the release page?",
                "Update available", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
            {
                reportErrors = true;
                Process.Start(new ProcessStartInfo(release.ReleasePage.AbsoluteUri) { UseShellExecute = true });
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or
            Win32Exception or InvalidOperationException or IOException)
        {
            Trace.TraceWarning("Update check failed: {0}", ex);
            if (reportErrors && !IsUnavailable())
            {
                MessageBox.Show(owner, $"Could not check for updates or open the release page.\n\n{ex.Message}",
                    "Check for updates", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
        finally
        {
            checkingForUpdates = false;
            if (!owner.IsDisposed && !owner.Disposing)
            {
                CheckingChanged?.Invoke(false);
            }
        }
    }

    private bool IsUnavailable() => owner.IsDisposed || owner.Disposing || isShuttingDown();

    internal static async Task<AvailableRelease?> CheckReleaseAsync(HttpClient client, string currentVersion, CancellationToken cancellationToken = default)
    {
        string current = currentVersion.Split('+')[0];
        string[] currentParts = current.Split('-', 2);
        if (!TryParseVersion(currentParts[0], out Version? installed))
        {
            throw new InvalidOperationException($"The installed version '{currentVersion}' is invalid.");
        }

        using HttpRequestMessage request = new(HttpMethod.Get, LatestRelease);
        request.Headers.UserAgent.ParseAdd("YACMan-Update-Checker");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using HttpResponseMessage response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        ReleaseResponse? release = await response.Content.ReadFromJsonAsync<ReleaseResponse>(cancellationToken: cancellationToken).ConfigureAwait(false);
        if (release?.TagName is not { } tag || !tag.StartsWith('v') ||
            !TryParseVersion(tag[1..], out Version? latest) || release.Draft != false || release.Prerelease != false ||
            !Uri.TryCreate(release.HtmlUrl, UriKind.Absolute, out Uri? page) ||
            page.Scheme != Uri.UriSchemeHttps || !string.Equals(page.Host, "github.com", StringComparison.OrdinalIgnoreCase) ||
            !page.IsDefaultPort || page.AbsolutePath != ReleasePagePrefix + tag || page.Query.Length != 0 || page.Fragment.Length != 0)
        {
            throw new JsonException("GitHub returned an invalid release response.");
        }

        int comparison = latest.CompareTo(installed);
        return comparison > 0 || (comparison == 0 && currentParts.Length == 2)
            ? new AvailableRelease(tag[1..], page)
            : null;
    }

    private static bool TryParseVersion(string value, [NotNullWhen(true)] out Version? version)
    {
        string[] parts = value.Split('.');
        if (parts.Length != 3 || parts.Any(part => part.Length == 0 ||
            (part.Length > 1 && part[0] == '0') || part.Any(c => c is < '0' or > '9')) ||
            !Version.TryParse(value, out version))
        {
            version = null;
            return false;
        }
        return true;
    }

    internal sealed record AvailableRelease(string Version, Uri ReleasePage);

    private sealed record ReleaseResponse(
        [property: JsonPropertyName("tag_name")] string? TagName,
        [property: JsonPropertyName("html_url")] string? HtmlUrl,
        [property: JsonPropertyName("draft")] bool? Draft,
        [property: JsonPropertyName("prerelease")] bool? Prerelease);
}
