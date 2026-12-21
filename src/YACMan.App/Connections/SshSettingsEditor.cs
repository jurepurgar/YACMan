using YACMan.Core.ConnectionSettings.Ssh;
using YACMan.Core.ConnectionTree;

namespace YACMan.App.Connections;

internal sealed class SshSettingsEditor : Panel
{
    private readonly CheckBox inherit = new() { Text = "Inherit from parent", AutoSize = true, Dock = DockStyle.Top };
    private readonly Label source = new() { AutoSize = true };
    private readonly LinkLabel sourceLink = new() { Text = "Edit source", AutoSize = true, Visible = false };
    private readonly NumericUpDown port = new() { Minimum = 1, Maximum = 65535 };
    private readonly TableLayoutPanel fields = DialogLayout.Fields();
    private readonly ResolvedSetting<SshConnectionSettings> inherited;
    private readonly SshConnectionSettings? original;
    private readonly SettingsEditingContext context;
    private readonly bool global;
    private int? draftPort;

    public SshSettingsEditor(SettingsEditingContext context, SettingsOverrides local)
    {
        Dock = DockStyle.Fill;
        this.context = context;
        global = context.Level == SettingsEditingLevel.Global;
        inherited = context.InheritedSection(SshConnectionSettings.Default);
        original = local.GetSection<SshConnectionSettings>();
        draftPort = original?.Port;
        DialogLayout.AddRow(fields, "&Port:", port);
        Controls.Add(fields);
        if (global)
        {
            port.Value = original?.Port ?? inherited.Value.Port;
            return;
        }
        FlowLayoutPanel sourceRow = new() { AutoSize = true, Dock = DockStyle.Top, FlowDirection = FlowDirection.LeftToRight };
        sourceRow.Controls.Add(inherit);
        sourceRow.Controls.Add(source);
        sourceRow.Controls.Add(sourceLink);
        Controls.Add(sourceRow);
        sourceLink.LinkClicked += (_, _) => context.OpenSource(inherited.Source);
        inherit.Checked = original is null;
        ShowValues();
        inherit.CheckedChanged += (_, _) =>
        {
            if (inherit.Checked)
            {
                draftPort = (int)port.Value;
            }
            ShowValues();
        };
    }

    public SettingsOverrides Apply(SettingsOverrides settings)
    {
        SshConnectionSettings? value = !global && inherit.Checked ? null : new((int)port.Value);
        if (Equals(value, original))
        {
            value = original;
        }
        List<SettingsSection> sections = [.. settings.Sections.Where(section => section is not SshConnectionSettings)];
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

    private void ShowValues()
    {
        port.Value = inherit.Checked ? inherited.Value.Port : draftPort ?? inherited.Value.Port;
        fields.Enabled = !inherit.Checked;
        source.Text = inherit.Checked ? "" : "Source: this item";
        sourceLink.Text = SettingsEditingContext.SourceLinkText(inherited.Source);
        sourceLink.Visible = inherit.Checked && inherited.Source.Kind != SettingsSourceKind.ProtocolDefault && context.Service is not null;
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
