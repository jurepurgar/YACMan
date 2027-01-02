using YACMan.Core.ConnectionSettings.Mcp;
using YACMan.Core.ConnectionSettings.Ssh;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;

namespace YACMan.Core.Storage;

public sealed class ConnectionFileData
{
    public ConnectionFileData(ConnectionDocument document, IEnumerable<ProtectedSecret> secrets, IEnumerable<SshHostKey>? hostKeys = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        Document = document;
        Secrets = StorageValidation.CopySecrets(secrets, document.Id);
        HostKeys = StorageValidation.CopyHostKeys(hostKeys);
    }

    public ConnectionDocument Document { get; }
    public IReadOnlyList<ProtectedSecret> Secrets { get; }
    public IReadOnlyList<SshHostKey> HostKeys { get; }
}

public sealed class GlobalData
{
    public GlobalData(SettingsOverrides defaults, IEnumerable<CredentialProfile> profiles,
        IEnumerable<ProtectedSecret> secrets, IEnumerable<SshHostKey>? hostKeys = null, ServerSortOrder serverSortOrder = ServerSortOrder.Name,
        int? connectedIconColorArgb = null, int? disconnectedIconColorArgb = null, bool useModernVisualStyles = false,
        bool showSessionTabs = false, bool mcpEnabled = false, int mcpPort = 0,
        McpApprovalMode mcpApprovalMode = McpApprovalMode.ApproveEveryCall, IEnumerable<string>? mcpAllowedTools = null,
        bool suppressWhatsNew = false, string? lastWhatsNewVersion = null)
    {
        ArgumentNullException.ThrowIfNull(defaults);
        ArgumentNullException.ThrowIfNull(profiles);
        if (lastWhatsNewVersion is not null && !Version.TryParse(lastWhatsNewVersion, out _))
        {
            throw new ArgumentException("The last What's New version must be a valid version.", nameof(lastWhatsNewVersion));
        }
        if (!Enum.IsDefined(serverSortOrder))
        {
            throw new ArgumentOutOfRangeException(nameof(serverSortOrder));
        }
        if (mcpPort is < 0 or > 65535 || (mcpEnabled && mcpPort == 0))
        {
            throw new ArgumentOutOfRangeException(nameof(mcpPort));
        }
        if (!Enum.IsDefined(mcpApprovalMode))
        {
            throw new ArgumentOutOfRangeException(nameof(mcpApprovalMode));
        }
        // Reuse workspace validation for global profile scope and duplicate identities.
        ConnectionWorkspace workspace = new([], defaults, profiles);
        Defaults = workspace.GlobalDefaults;
        Profiles = workspace.GlobalProfiles;
        Secrets = StorageValidation.CopySecrets(secrets, null);
        HostKeys = StorageValidation.CopyHostKeys(hostKeys);
        ServerSortOrder = serverSortOrder;
        ConnectedIconColorArgb = connectedIconColorArgb;
        DisconnectedIconColorArgb = disconnectedIconColorArgb;
        UseModernVisualStyles = useModernVisualStyles;
        ShowSessionTabs = showSessionTabs;
        McpEnabled = mcpEnabled;
        McpPort = mcpPort;
        McpApprovalMode = mcpApprovalMode;
        SuppressWhatsNew = suppressWhatsNew;
        LastWhatsNewVersion = lastWhatsNewVersion;
        string[] tools = (mcpAllowedTools ?? McpToolIds.ReadOnly).ToArray();
        if (tools.Any(string.IsNullOrWhiteSpace) || tools.Any(id => !string.Equals(id, id.Trim(), StringComparison.Ordinal)) ||
            tools.Distinct(StringComparer.Ordinal).Count() != tools.Length)
        {
            throw new ArgumentException("Global MCP tool IDs must be nonempty, trimmed and unique.", nameof(mcpAllowedTools));
        }
        if (!tools.Contains(McpToolIds.ReadConnectionTree, StringComparer.Ordinal))
        {
            tools = [McpToolIds.ReadConnectionTree, .. tools];
        }
        McpAllowedTools = Array.AsReadOnly(tools);
    }

    public SettingsOverrides Defaults { get; }
    public IReadOnlyList<CredentialProfile> Profiles { get; }
    public IReadOnlyList<ProtectedSecret> Secrets { get; }
    public IReadOnlyList<SshHostKey> HostKeys { get; }
    public ServerSortOrder ServerSortOrder { get; }
    public int? ConnectedIconColorArgb { get; }
    public int? DisconnectedIconColorArgb { get; }
    public bool UseModernVisualStyles { get; }
    public bool ShowSessionTabs { get; }
    public bool McpEnabled { get; }
    public int McpPort { get; }
    public McpApprovalMode McpApprovalMode { get; }
    public IReadOnlyList<string> McpAllowedTools { get; }
    public bool SuppressWhatsNew { get; }
    public string? LastWhatsNewVersion { get; }
}

public sealed record ApplicationData(GlobalData Settings, SessionData Session);

internal static class StorageValidation
{
    public static IReadOnlyList<SshHostKey> CopyHostKeys(IEnumerable<SshHostKey>? hostKeys)
    {
        SshHostKey[] copy = hostKeys?.ToArray() ?? [];
        List<SshHostKey> validated = [];
        foreach (SshHostKey key in copy)
        {
            if (key is null || validated.Any(existing => existing.IsSameEndpoint(key)))
            {
                throw new ArgumentException("Host keys must have unique host and port pairs.", nameof(hostKeys));
            }
            validated.Add(key);
        }
        return Array.AsReadOnly(copy);
    }

    public static IReadOnlyList<ProtectedSecret> CopySecrets(IEnumerable<ProtectedSecret> secrets, Guid? fileId)
    {
        ArgumentNullException.ThrowIfNull(secrets);
        ProtectedSecret[] copy = [.. secrets];
        HashSet<SecretReference> references = [];
        foreach (ProtectedSecret secret in copy)
        {
            if (secret is null || secret.Reference.FileId != fileId || !references.Add(secret.Reference))
            {
                throw new ArgumentException("Secrets must have unique references in the correct scope.", nameof(secrets));
            }
        }
        return Array.AsReadOnly(copy);
    }
}

public sealed class UnsupportedFileVersionException(string path, int version, int supportedVersion)
    : IOException($"File '{path}' has version {version}, but this application supports up to version {supportedVersion}.")
{
    public int Version { get; } = version;
    public int SupportedVersion { get; } = supportedVersion;
}
