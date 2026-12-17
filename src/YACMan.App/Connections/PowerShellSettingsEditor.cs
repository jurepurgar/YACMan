using YACMan.Core.ConnectionSettings.PowerShell;
using YACMan.Core.ConnectionTree;

namespace YACMan.App.Connections;

internal sealed class PowerShellSettingsEditor : Panel
{
    private readonly CheckBox inherit = new() { Text = "Inherit from parent", AutoSize = true, Dock = DockStyle.Top };
    private readonly Label source = new() { AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(0, 0, 0, 8) };
    private readonly CheckBox https = new() { Text = "Use HTTPS", AutoSize = true };
    private readonly NumericUpDown port = new() { Minimum = 1, Maximum = 65535 };
    private readonly TextBox configuration = new();
    private readonly TableLayoutPanel fields = DialogLayout.Fields();
    private readonly ResolvedSetting<PowerShellRemotingSettings> inherited;
    private readonly PowerShellRemotingSettings? original;
    private bool draftHttps;
    private int draftPort;
    private string draftConfiguration;

    public PowerShellSettingsEditor(SettingsEditingContext context, SettingsOverrides local)
    {
        Dock = DockStyle.Fill;
        inherited = context.InheritedSection(PowerShellRemotingSettings.Default);
        original = local.GetSection<PowerShellRemotingSettings>();
        PowerShellRemotingSettings initial = original ?? inherited.Value;
        draftHttps = initial.UseHttps;
        draftPort = initial.Port;
        draftConfiguration = initial.ConfigurationName;
        DialogLayout.AddRow(fields, "Transport:", https);
        DialogLayout.AddRow(fields, "&Port:", port);
        DialogLayout.AddRow(fields, "&Configuration name:", configuration);
        Controls.Add(fields);
        Controls.Add(source);
        Controls.Add(inherit);
        inherit.Checked = original is null;
        ShowValues();
        inherit.CheckedChanged += (_, _) =>
        {
            if (inherit.Checked)
            {
                draftHttps = https.Checked;
                draftPort = (int)port.Value;
                draftConfiguration = configuration.Text;
            }
            ShowValues();
        };
    }

    public SettingsOverrides Apply(SettingsOverrides settings)
    {
        PowerShellRemotingSettings? value = inherit.Checked ? null : ReadValues();
        if (Equals(value, original))
        {
            value = original;
        }
        List<SettingsSection> sections = [.. settings.Sections.Where(section => section is not PowerShellRemotingSettings)];
        if (value is not null)
        {
            sections.Add(value);
        }
        if (sections.Count == settings.Sections.Count && sections.All(section => settings.Sections.Contains(section)))
        {
            return settings;
        }
        return new(sections, settings.Credentials);
    }

    private PowerShellRemotingSettings ReadValues() => new(https.Checked, (int)port.Value, configuration.Text);

    private void ShowValues()
    {
        https.Checked = inherit.Checked ? inherited.Value.UseHttps : draftHttps;
        port.Value = inherit.Checked ? inherited.Value.Port : draftPort;
        configuration.Text = inherit.Checked ? inherited.Value.ConfigurationName : draftConfiguration;
        fields.Enabled = !inherit.Checked;
        source.Text = inherit.Checked ? $"Source: {Describe(inherited.Source)}" : "Source: this item";
    }

    private static string Describe(SettingsSource source) => source.Kind switch
    {
        SettingsSourceKind.ProtocolDefault => "protocol default",
        SettingsSourceKind.Global => "global defaults",
        SettingsSourceKind.File => "connection file",
        SettingsSourceKind.Node => $"parent group ({source.NodeId})",
        _ => throw new ArgumentOutOfRangeException(nameof(source))
    };
}
