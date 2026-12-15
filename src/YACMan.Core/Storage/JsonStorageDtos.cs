using System.Text.Json;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;

namespace YACMan.Core.Storage;

internal sealed record ConnectionFileDto(int Version, string Kind, Guid Id, string Name, SettingsOverrides Overrides,
    CredentialProfile[] Profiles, SecretDto[] Secrets, ConnectionGroup[] Groups);
internal sealed record GlobalFileDto(int Version, string Kind, SettingsOverrides Defaults, CredentialProfile[] Profiles,
    SecretDto[] Secrets, string[] OpenFiles);
internal sealed record SessionFileDto(int Version, string Kind, RememberedConnection[] Connections,
    WindowPlacement? MainWindow = null, int? TreeWidth = null);
internal sealed record SectionDto(string Kind, JsonElement Value);
internal sealed record SecretDto(SecretReference Reference, SecretKind Kind, string Name, string? ProviderId,
    byte[]? Ciphertext, string? Username, string? Domain);
