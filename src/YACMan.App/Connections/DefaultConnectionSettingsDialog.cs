using YACMan.Abstractions.Secrets;
using YACMan.App.Credentials;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;

namespace YACMan.App.Connections;

internal sealed class DefaultConnectionSettingsDialog : Form
{
    private readonly CredentialSettingsEditor credentials;
    private readonly RdpSettingsEditor rdp;
    private readonly SshSettingsEditor ssh;
    private readonly PowerShellSettingsEditor powerShell;
    private readonly SecretProtectionEditor secretProtection;
    private readonly SettingsOverrides original;

    public DefaultConnectionSettingsDialog(ProfileEditingService service)
    {
        Text = "Default connection settings";
        original = service.Workspace.GlobalDefaults;
        SettingsEditingContext context = new(service.Workspace, Guid.Empty, SettingsEditingLevel.Global, null, service);
        secretProtection = new(context, original, service.Secrets);
        context.SecretProtectionConfigurationDraft = secretProtection.GetEffectiveConfiguration;
        credentials = new(context, original.Credentials, service.Secrets);
        rdp = new(context, original, service.Secrets);
        ssh = new(context, original);
        powerShell = new(context, original);
        TabControl tabs = new();
        tabs.TabPages.Add(DialogLayout.Page("Credentials", credentials));
        tabs.TabPages.Add(DialogLayout.Page("RDP settings", rdp));
        tabs.TabPages.Add(DialogLayout.Page("SSH settings", ssh));
        tabs.TabPages.Add(DialogLayout.Page("PowerShell remoting", powerShell));
        tabs.TabPages.Add(DialogLayout.Page("Secret protection", secretProtection));
        DialogLayout.Initialize(this, tabs, null, Confirm_Click);
    }

    public SettingsOverrides ResultOverrides { get; private set; } = SettingsOverrides.Empty;
    public IReadOnlyList<ProtectedSecret> NewSecrets { get; private set; } = [];

    private void Confirm_Click(object? sender, EventArgs e)
    {
        try
        {
            SettingsOverrides sections = powerShell.Apply(ssh.Apply(rdp.Apply(secretProtection.Apply(original), original.Credentials)));
            IReadOnlyDictionary<string, ProviderConfiguration> before = original.GetSection<SecretProtectionSettings>()?.Configurations ?? new Dictionary<string, ProviderConfiguration>();
            IReadOnlyDictionary<string, ProviderConfiguration> after = sections.GetSection<SecretProtectionSettings>()?.Configurations ?? new Dictionary<string, ProviderConfiguration>();
            bool protectionChanged = before.Any(pair => !after.TryGetValue(pair.Key, out ProviderConfiguration? value) || !pair.Value.HasSameValue(value));
            if (protectionChanged && MessageBox.Show(this,
                "Only open connection files using these protection settings will be updated. Open all affected files before changing the settings, then save them afterward.\n\nContinue?",
                "Change secret protection", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            {
                return;
            }
            (ProfileSelection? selection, ProtectedSecret? secret) = credentials.Read("Global credentials");
            ResultOverrides = Equals(selection, sections.Credentials) ? sections : new(sections.Sections, selection);
            NewSecrets = [.. new[] { secret, rdp.NewSecret }.OfType<ProtectedSecret>()];
            DialogResult = DialogResult.OK;
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or SecretProtectionException)
        {
            MessageBox.Show(this, ex.Message, "Invalid settings", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
