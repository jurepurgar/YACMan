using System.Text.Json;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;

namespace YACMan.Core.Storage;

internal sealed record ConnectionFileDto(int Version, string Kind, Guid Id, string Name, SettingsOverrides Overrides,
    CredentialProfile[] Profiles, SecretDto[] Secrets, ConnectionGroup[] Groups, HostKeyDto[]? HostKeys = null);
internal sealed record ApplicationFileDto(int Version, string Kind, GlobalSettingsDto Settings, SessionDto Session);
internal sealed record GlobalSettingsDto(SettingsOverrides Defaults, CredentialProfile[] Profiles, SecretDto[] Secrets,
    HostKeyDto[]? HostKeys = null, ServerSortOrder ServerSortOrder = ServerSortOrder.Name,
    int? ConnectedIconColorArgb = null, int? DisconnectedIconColorArgb = null, bool UseModernVisualStyles = false,
    bool ShowSessionTabs = false, bool McpEnabled = false, int McpPort = 0,
    McpApprovalMode McpApprovalMode = McpApprovalMode.ApproveEveryCall, string[]? McpAllowedTools = null,
    bool SuppressWhatsNew = false, string? LastWhatsNewVersion = null);
internal sealed record HostKeyDto(string Host, int Port, string Algorithm, byte[] Key);
internal sealed record SessionDto(string[] OpenFiles, RememberedConnection[] Connections, WindowPlacement? MainWindow, int? TreeWidth);
internal sealed record SectionDto(string Kind, JsonElement Value);
internal sealed record SecretDto(SecretReference Reference, SecretKind Kind, string Name, string? ProviderId,
    byte[]? Ciphertext, string? Username, string? Domain, string? PrivateKeyPath = null, bool HasPassphrase = false);
