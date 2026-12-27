using YACMan.Abstractions.Secrets;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;
using YACMan.Secrets.Certificate;

namespace YACMan.App.Connections;

internal sealed class SecretProtectionEditor : TabControl
{
    private readonly SettingsEditingContext context;
    private readonly SecretProtectionSettings? original;
    private readonly Dictionary<string, ProviderConfiguration> configurations;
    private readonly List<ProviderPage> pages = [];

    public SecretProtectionEditor(SettingsEditingContext context, SettingsOverrides settings, SecretStore secrets)
    {
        this.context = context;
        original = settings.GetSection<SecretProtectionSettings>();
        configurations = new(original?.Configurations ?? new Dictionary<string, ProviderConfiguration>(), StringComparer.Ordinal);
        Dock = DockStyle.Fill;
        IReadOnlyList<SecretProtectorDescriptor> providers = secrets.Providers;
        foreach (SecretProtectorDescriptor provider in providers)
        {
            AddProvider(provider.Id, provider.DisplayName, provider.RequiresConfiguration, true);
        }
        foreach (string id in configurations.Keys.Concat(context.CurrentWorkspace.GlobalDefaults.GetSection<SecretProtectionSettings>()?.Configurations.Keys ?? []).Distinct(StringComparer.Ordinal))
        {
            if (!providers.Any(provider => provider.Id == id))
            {
                AddProvider(id, $"{id} (unavailable)", true, false);
            }
        }
        if (pages.Count == 0)
        {
            TabPages.Add(DialogLayout.Page("Providers", new Label { Text = "No protection providers available.", AutoSize = true }));
        }
    }

    public ProviderConfiguration? GetEffectiveConfiguration(string providerId)
    {
        return configurations.GetValueOrDefault(providerId) ?? (context.Level == SettingsEditingLevel.Global ? null :
            context.CurrentWorkspace.GlobalDefaults.GetSection<SecretProtectionSettings>()?.GetConfiguration(providerId));
    }

    public SettingsOverrides Apply(SettingsOverrides settings)
    {
        foreach (ProviderPage page in pages)
        {
            page.ValidateConfiguration();
        }
        if (original is not null && original.Configurations.Count == configurations.Count &&
            original.Configurations.All(pair => configurations.TryGetValue(pair.Key, out ProviderConfiguration? value) && value == pair.Value))
        {
            return settings;
        }
        if (original is null && configurations.Count == 0)
        {
            return settings;
        }
        List<SettingsSection> sections = [.. settings.Sections.Where(section => section is not SecretProtectionSettings)];
        if (configurations.Count > 0)
        {
            sections.Add(new SecretProtectionSettings(configurations));
        }
        return new(sections, settings.Credentials);
    }

    private void AddProvider(string id, string name, bool requiresConfiguration, bool available)
    {
        ProviderPage page = new(this, id, name, requiresConfiguration, available);
        pages.Add(page);
        TabPages.Add(page.Page);
    }

    private sealed class ProviderPage
    {
        private readonly SecretProtectionEditor owner;
        private readonly string id;
        private readonly bool global;
        private readonly bool requiresConfiguration;
        private readonly bool available;
        private readonly CheckBox inherit = new() { Text = "Inherit from global settings", AutoSize = true };
        private readonly Button clear = new() { Text = "Clear", AutoSize = true };
        private readonly Label source = new() { AutoSize = true };
        private readonly Label readOnly = new() { AutoSize = true, MaximumSize = new Size(480, 0) };
        private readonly CertificateProtectionSettingsControl? certificate;

        public ProviderPage(SecretProtectionEditor owner, string id, string name, bool requiresConfiguration, bool available)
        {
            this.owner = owner;
            this.id = id;
            this.requiresConfiguration = requiresConfiguration;
            this.available = available;
            global = owner.context.Level == SettingsEditingLevel.Global;
            Page = new TabPage(name) { Padding = new Padding(10), AutoScroll = true };
            TableLayoutPanel fields = DialogLayout.Fields();
            Page.Controls.Add(fields);
            bool configurable = requiresConfiguration || owner.configurations.ContainsKey(id) || owner.GetEffectiveConfiguration(id) is not null;
            if (!configurable)
            {
                DialogLayout.AddRow(fields, "", new Label { Text = "This provider has no configurable settings.", AutoSize = true });
                return;
            }
            inherit.Visible = !global;
            inherit.Checked = !global && !owner.configurations.ContainsKey(id);
            DialogLayout.AddRow(fields, "", inherit);
            DialogLayout.AddRow(fields, "", source);
            if (id == CertificateSecretProtector.ProviderId && available)
            {
                certificate = new CertificateProtectionSettingsControl();
                certificate.ConfigurationChanged += value =>
                {
                    owner.configurations[id] = ProviderConfiguration.Create(value);
                    Render();
                };
                DialogLayout.AddRow(fields, "", certificate);
            }
            else
            {
                DialogLayout.AddRow(fields, "", readOnly);
            }
            clear.Visible = global;
            DialogLayout.AddRow(fields, "", clear);
            clear.Dock = DockStyle.None;
            clear.Anchor = AnchorStyles.Left;
            inherit.CheckedChanged += (_, _) => InheritanceChanged();
            clear.Click += (_, _) =>
            {
                owner.configurations.Remove(id);
                Render();
            };
            Render();
        }

        public TabPage Page { get; }

        public void ValidateConfiguration()
        {
            if (requiresConfiguration && !global && !inherit.Checked && !owner.configurations.ContainsKey(id))
            {
                throw new ArgumentException($"Enter a configuration for {Page.Text} or choose to inherit it.");
            }
        }

        private void InheritanceChanged()
        {
            if (inherit.Checked)
            {
                owner.configurations.Remove(id);
            }
            else if (owner.context.CurrentWorkspace.GlobalDefaults.GetSection<SecretProtectionSettings>()?.GetConfiguration(id) is { } inherited)
            {
                owner.configurations[id] = inherited;
            }
            Render();
        }

        private void Render()
        {
            ProviderConfiguration? value = owner.GetEffectiveConfiguration(id);
            source.Text = inherit.Checked ? "Source: global settings" : "Source: this item";
            clear.Enabled = owner.configurations.ContainsKey(id);
            if (certificate is not null)
            {
                try
                {
                    certificate.ShowConfiguration(value?.Read<CertificateProtectionConfiguration>(), !inherit.Checked);
                }
                catch (SecretProtectionException exception)
                {
                    certificate.ShowConfigurationError(exception.Message, !inherit.Checked);
                }
            }
            else
            {
                string description = available ? "This provider configuration is read-only." : "This provider is unavailable; its configuration is read-only.";
                readOnly.Text = value is null ? description : $"Version {value.Version}: {value.Data.GetRawText()}\n{description}";
            }
        }
    }
}
