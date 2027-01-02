using YACMan.Core.ConnectionSettings.Mcp;
using YACMan.Core.ConnectionTree;

namespace YACMan.App.Mcp;

internal sealed class McpAccessSettingsEditor : UserControl
{
    private static readonly string[] AvailableActionToolIds = [.. McpToolIds.Actions];
    private readonly SettingsEditingContext context;
    private readonly CheckBox inherit = new() { Text = "Inherit from parent", AutoSize = true };
    private readonly CheckBox visible = new() { Text = "Make servers available to MCP clients", AutoSize = true };
    private readonly CheckedListBox allowedTools = new() { CheckOnClick = true, Dock = DockStyle.Fill, Height = 190 };
    private readonly Label source = new() { AutoSize = true };
    private readonly LinkLabel sourceLink = new() { Text = "Edit source", AutoSize = true, Visible = false };
    private readonly Label toolInfo = new()
    {
        AutoSize = true,
        Text = "Globally disabled tools cannot be changed here. A checked tool becomes available if enabled globally, subject to visibility and approval. " +
            "Connection-tree discovery is always enabled. Hover over a tool for its description."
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
            bool globallyEnabled = context.Service?.McpAllowedTools.Contains(toolId, StringComparer.Ordinal) == true;
            int index = allowedTools.Items.Add(new ToolItem(toolId, globallyEnabled));
            if (effective.AllowedToolIds.Contains(toolId, StringComparer.Ordinal))
            {
                allowedTools.SetItemChecked(index, true);
            }
        }
        allowedTools.ItemCheck += (_, e) =>
        {
            if (allowedTools.Items[e.Index] is ToolItem { GloballyEnabled: false })
            {
                e.NewValue = e.CurrentValue;
            }
        };
        McpToolTips.Attach(allowedTools, item => ((ToolItem)item).Id);

        sourceLink.LinkClicked += (_, _) => context.OpenSource(inherited.Source);
        TableLayoutPanel fields = DialogLayout.Fields();
        DialogLayout.AddRow(fields, "", inherit);
        DialogLayout.AddRow(fields, "", source);
        DialogLayout.AddRow(fields, "", sourceLink);
        DialogLayout.AddRow(fields, "", visible);
        DialogLayout.AddRow(fields, "Allowed tools:", allowedTools);
        DialogLayout.AddRow(fields, "", toolInfo);
        Controls.Add(fields);
        Dock = DockStyle.Fill;
        UpdateControls();
    }

    public SettingsOverrides Apply(SettingsOverrides overrides)
    {
        McpAccessSettings? value = inherit.Checked
            ? null
            : new(visible.Checked, [.. allowedTools.CheckedItems.Cast<ToolItem>().Select(item => item.Id)]);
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
    }

    private static string Describe(SettingsSource source) => source.Kind switch
    {
        SettingsSourceKind.ProtocolDefault => "the default (hidden)",
        SettingsSourceKind.Global => "global defaults",
        SettingsSourceKind.File => "the connection file",
        SettingsSourceKind.Node => "the parent group",
        _ => throw new ArgumentOutOfRangeException(nameof(source))
    };

    private sealed record ToolItem(string Id, bool GloballyEnabled)
    {
        public override string ToString() => GloballyEnabled ? Id : $"{Id} (disabled globally)";
    }

    private static bool Same(McpAccessSettings? left, McpAccessSettings? right) => left is null
        ? right is null
        : right is not null && left.McpVisible == right.McpVisible && left.AllowedToolIds.SequenceEqual(right.AllowedToolIds, StringComparer.Ordinal);
}
