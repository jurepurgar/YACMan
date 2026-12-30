using YACMan.Core.ConnectionSettings.Mcp;
using YACMan.Core.ConnectionTree;

namespace YACMan.App.Mcp;

internal sealed class McpAccessSettingsEditor : UserControl
{
    private static readonly string[] AvailableActionToolIds = [.. McpToolIds.Actions];
    private readonly SettingsEditingContext context;
    private readonly CheckBox inherit = new() { Text = "Inherit from parent", AutoSize = true };
    private readonly CheckBox visible = new() { Text = "MCP visible", AutoSize = true };
    private readonly CheckedListBox allowedTools = new() { CheckOnClick = true, Dock = DockStyle.Fill, Height = 190 };
    private readonly Label source = new() { AutoSize = true };
    private readonly LinkLabel sourceLink = new() { Text = "Edit source", AutoSize = true, Visible = false };
    private readonly Label noTools = new()
    {
        AutoSize = true,
        Text = "No remote action tools are available yet. Connection-tree discovery is global and is not configured here."
    };
    private readonly ResolvedSetting<McpAccessSettings> inherited;
    private readonly McpAccessSettings? original;

    public McpAccessSettingsEditor(SettingsEditingContext context, SettingsOverrides local)
    {
        this.context = context;
        original = local.GetSection<McpAccessSettings>();
        inherited = context.InheritedSection(McpAccessSettings.Default);
        inherit.Checked = original is null;
        inherit.CheckedChanged += (_, _) => UpdateControls();
        visible.Checked = (original ?? inherited.Value).McpVisible;

        McpAccessSettings effective = original ?? inherited.Value;
        foreach (string toolId in AvailableActionToolIds.Concat(effective.AllowedToolIds).Distinct(StringComparer.Ordinal))
        {
            int index = allowedTools.Items.Add(toolId);
            if (effective.AllowedToolIds.Contains(toolId, StringComparer.Ordinal))
            {
                allowedTools.SetItemChecked(index, true);
            }
        }

        sourceLink.LinkClicked += (_, _) => context.OpenSource(inherited.Source);
        TableLayoutPanel fields = DialogLayout.Fields();
        DialogLayout.AddRow(fields, "", inherit);
        DialogLayout.AddRow(fields, "", source);
        DialogLayout.AddRow(fields, "", sourceLink);
        DialogLayout.AddRow(fields, "", visible);
        DialogLayout.AddRow(fields, "Allowed tools:", allowedTools);
        DialogLayout.AddRow(fields, "", noTools);
        Controls.Add(fields);
        Dock = DockStyle.Fill;
        UpdateControls();
    }

    public SettingsOverrides Apply(SettingsOverrides overrides)
    {
        McpAccessSettings? value = inherit.Checked
            ? null
            : new(visible.Checked, [.. allowedTools.CheckedItems.Cast<string>()]);
        McpAccessSettings? current = overrides.GetSection<McpAccessSettings>();
        if (Same(value, current))
        {
            return overrides;
        }

        List<SettingsSection> sections = [.. overrides.Sections.Where(section => section is not McpAccessSettings)];
        if (value is not null)
        {
            sections.Add(value);
        }
        return new(sections, overrides.Credentials);
    }

    private void UpdateControls()
    {
        bool isInherited = inherit.Checked;
        visible.Enabled = !isInherited;
        allowedTools.Enabled = !isInherited && AvailableActionToolIds.Length > 0;
        source.Text = isInherited ? $"Inherited from {Describe(inherited.Source)}" : "Source: this item";
        sourceLink.Text = inherited.Source.Kind switch
        {
            SettingsSourceKind.Global => "Edit global defaults",
            SettingsSourceKind.File => "Edit connection file",
            SettingsSourceKind.Node => "Edit parent group",
            _ => "Edit source"
        };
        sourceLink.Visible = isInherited && inherited.Source.Kind is not SettingsSourceKind.ProtocolDefault && context.Service is not null;
        noTools.Visible = AvailableActionToolIds.Length == 0;
    }

    private static string Describe(SettingsSource source) => source.Kind switch
    {
        SettingsSourceKind.ProtocolDefault => "the default (hidden)",
        SettingsSourceKind.Global => "global defaults",
        SettingsSourceKind.File => "the connection file",
        SettingsSourceKind.Node => "the parent group",
        _ => throw new ArgumentOutOfRangeException(nameof(source))
    };

    private static bool Same(McpAccessSettings? left, McpAccessSettings? right) => left is null
        ? right is null
        : right is not null && left.McpVisible == right.McpVisible && left.AllowedToolIds.SequenceEqual(right.AllowedToolIds, StringComparer.Ordinal);
}
