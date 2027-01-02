using System.Security;
using System.Text.Json;
using YACMan.Core.Secrets;
using YACMan.Core.Storage;
using YACMan.Secrets.Certificate;
using YACMan.Secrets.Dpapi;

namespace YACMan.App;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        Application.SetDefaultFormRevealMode(FormRevealMode.Deferred);
        using SecretStore secrets = new([new DpapiSecretProtector(), new CertificateSecretProtector()]);
        WorkspaceSession workspace;
        try
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(local))
            {
                throw new InvalidOperationException("The local application data folder is unavailable.");
            }
            string path = Path.Combine(local, "YACMan", "application.json");
            workspace = WorkspaceSession.Load(path, new JsonFileStorage(), secrets);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException
            or InvalidOperationException or NotSupportedException or SecurityException)
        {
            MessageBox.Show($"Application state could not be loaded. No state was overwritten.\n\n{ex.Message}",
                "YACMan startup failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        Application.SetDefaultVisualStylesMode(workspace.UseModernVisualStyles ? VisualStylesMode.Net11 : VisualStylesMode.Classic);
        Application.Run(new MainForm(StartupOptions.Parse(args), workspace, secrets));
    }
}

internal sealed record StartupOptions(string[] Files, bool McpAvailable)
{
    public static StartupOptions Parse(string[] args)
    {
        const string switchName = "--enable-mcp";
        return new([.. args.Where(arg => !string.Equals(arg, switchName, StringComparison.OrdinalIgnoreCase))],
            args.Any(arg => string.Equals(arg, switchName, StringComparison.OrdinalIgnoreCase)));
    }
}
