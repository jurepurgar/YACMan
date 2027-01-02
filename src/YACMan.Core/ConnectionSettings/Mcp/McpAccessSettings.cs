using YACMan.Core.ConnectionTree;

namespace YACMan.Core.ConnectionSettings.Mcp;

public sealed record McpAccessSettings : SettingsSection
{
    public static McpAccessSettings Default { get; } = new(false, []);

    public McpAccessSettings(bool mcpVisible, IReadOnlyList<string> allowedToolIds)
    {
        ArgumentNullException.ThrowIfNull(allowedToolIds);
        string[] copy = [.. allowedToolIds];
        if (copy.Any(string.IsNullOrWhiteSpace) || copy.Any(id => !string.Equals(id, id.Trim(), StringComparison.Ordinal)))
        {
            throw new ArgumentException("Allowed MCP tool IDs must be non-empty and trimmed.", nameof(allowedToolIds));
        }
        if (copy.Distinct(StringComparer.Ordinal).Count() != copy.Length)
        {
            throw new ArgumentException("Allowed MCP tool IDs must be unique.", nameof(allowedToolIds));
        }

        McpVisible = mcpVisible;
        AllowedToolIds = Array.AsReadOnly(copy);
    }

    public bool McpVisible { get; }
    public IReadOnlyList<string> AllowedToolIds { get; }
}
