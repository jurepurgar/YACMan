using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using YACMan.Core.ConnectionSettings.Mcp;
using YACMan.Core.ConnectionSettings.PowerShell;
using YACMan.Core.ConnectionSettings.Rdp;
using YACMan.Core.ConnectionSettings.Ssh;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;

namespace YACMan.Core.Storage;

public sealed class JsonFileStorage
{
    public const int CurrentVersion = 2;
    private const int MaxJsonDepth = 512;
    private const string ConnectionKind = "connections";
    private const string ApplicationKind = "application";
    private readonly JsonSerializerOptions options = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        DefaultJsonTypeInfoResolver resolver = new();
        resolver.Modifiers.Add(ConfigureModelContract);
        return new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true,
            MaxDepth = MaxJsonDepth,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            RespectRequiredConstructorParameters = true,
            RespectNullableAnnotations = true,
            AllowDuplicateProperties = false,
            TypeInfoResolver = resolver,
            Converters = { new SettingsSectionConverter(), new JsonStringEnumConverter(allowIntegerValues: false) }
        };
    }

    private static void ConfigureModelContract(JsonTypeInfo info)
    {
        if (info.Type == typeof(ConnectionFileDto) || info.Type == typeof(GlobalSettingsDto))
        {
            JsonPropertyInfo hostKeys = info.Properties.First(property => property.Name == "hostKeys");
            hostKeys.ShouldSerialize = static (_, value) => value is HostKeyDto[] { Length: > 0 };
        }
        if (info.Type == typeof(SecretDto))
        {
            info.Properties.First(property => property.Name == "privateKeyPath").ShouldSerialize = static (_, value) => value is not null;
            info.Properties.First(property => property.Name == "hasPassphrase").ShouldSerialize = static (_, value) => (bool)value!;
        }
        if (info.Type == typeof(GlobalSettingsDto))
        {
            JsonPropertyInfo sortOrder = info.Properties.First(property => property.Name == "serverSortOrder");
            sortOrder.ShouldSerialize = static (_, value) => (ServerSortOrder)value! != ServerSortOrder.Name;
            info.Properties.First(property => property.Name == "connectedIconColorArgb").ShouldSerialize =
                static (_, value) => value is not null;
            info.Properties.First(property => property.Name == "disconnectedIconColorArgb").ShouldSerialize =
                static (_, value) => value is not null;
            info.Properties.First(property => property.Name == "useModernVisualStyles").ShouldSerialize =
                static (_, value) => (bool)value!;
            info.Properties.First(property => property.Name == "showSessionTabs").ShouldSerialize =
                static (_, value) => (bool)value!;
            info.Properties.First(property => property.Name == "mcpEnabled").ShouldSerialize =
                static (_, value) => (bool)value!;
            info.Properties.First(property => property.Name == "mcpPort").ShouldSerialize =
                static (_, value) => (int)value! != 0;
            info.Properties.First(property => property.Name == "mcpApprovalMode").ShouldSerialize =
                static (_, value) => (McpApprovalMode)value! != McpApprovalMode.ApproveEveryCall;
            info.Properties.First(property => property.Name == "suppressWhatsNew").ShouldSerialize = static (_, value) => (bool)value!;
            info.Properties.First(property => property.Name == "lastWhatsNewVersion").ShouldSerialize = static (_, value) => value is not null;
        }
        if (info.Type == typeof(ConnectionGroup))
        {
            JsonPropertyInfo groups = info.Properties.First(property => property.Name == "groups");
            groups.ShouldSerialize = static (_, value) => ((IReadOnlyList<ConnectionGroup>)value!).Count != 0;
        }
        if (info.Type == typeof(RdpConnectionSettings))
        {
            JsonPropertyInfo administerServer = info.Properties.First(property => property.Name == "connectToAdministerServer");
            administerServer.ShouldSerialize = static (_, value) => (bool)value!;
        }
        if (info.Type == typeof(RdpGatewaySettings))
        {
            JsonPropertyInfo directSecret = info.Properties.First(property => property.Name == "directSecret");
            directSecret.ShouldSerialize = static (_, value) => value is not null;
        }
        if (typeof(SettingsSection).IsAssignableFrom(info.Type))
        {
            JsonPropertyInfo? references = info.Properties.FirstOrDefault(property => property.Name == "profileReferences");
            if (references is not null)
            {
                info.Properties.Remove(references);
            }
        }
    }

    public ConnectionFileData LoadConnection(string path)
    {
        JsonNode node = Read(path, ConnectionKind);
        ValidateModels(node, connection: true);
        ConnectionFileDto dto = Deserialize<ConnectionFileDto>(node);
        ConnectionDocument document = new(dto.Id, dto.Name, dto.Groups, dto.Overrides, dto.Profiles);
        return new(document, dto.Secrets.Select(FromDto), dto.HostKeys?.Select(FromDto));
    }

    public ApplicationData LoadApplication(string path)
    {
        JsonNode node = Read(path, ApplicationKind);
        JsonObject root = RequireObject(node);
        JsonObject settings = RequireObject(root["settings"]);
        ValidateModels(settings, connection: false);
        JsonObject session = RequireObject(root["session"]);
        _ = RequireArray(session["openFiles"]);
        foreach (JsonNode? item in RequireArray(session["connections"]))
        {
            RequireModel(item, typeof(RememberedConnection));
        }
        if (session["mainWindow"] is { } window)
        {
            RequireModel(window, typeof(WindowPlacement));
        }
        ApplicationFileDto dto = Deserialize<ApplicationFileDto>(node);
        if (dto.Session.Connections.Distinct().Count() != dto.Session.Connections.Length)
        {
            throw new JsonException("Remembered connections must be unique.");
        }
        return new(new(dto.Settings.Defaults, dto.Settings.Profiles, dto.Settings.Secrets.Select(FromDto),
                dto.Settings.HostKeys?.Select(FromDto), dto.Settings.ServerSortOrder,
                dto.Settings.ConnectedIconColorArgb, dto.Settings.DisconnectedIconColorArgb, dto.Settings.UseModernVisualStyles,
                dto.Settings.ShowSessionTabs, dto.Settings.McpEnabled, dto.Settings.McpPort, dto.Settings.McpApprovalMode, dto.Settings.McpAllowedTools,
                dto.Settings.SuppressWhatsNew, dto.Settings.LastWhatsNewVersion),
            new(dto.Session.Connections, dto.Session.MainWindow, dto.Session.TreeWidth, dto.Session.OpenFiles));
    }

    public void SaveApplication(string path, ApplicationData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(data.Settings);
        ArgumentNullException.ThrowIfNull(data.Session);
        GlobalData settings = data.Settings;
        SessionData session = data.Session;
        Save(path, new ApplicationFileDto(CurrentVersion, ApplicationKind,
            new(settings.Defaults, [.. settings.Profiles], [.. settings.Secrets.Select(ToDto)],
                [.. settings.HostKeys.Select(ToDto)], settings.ServerSortOrder,
                settings.ConnectedIconColorArgb, settings.DisconnectedIconColorArgb, settings.UseModernVisualStyles, settings.ShowSessionTabs,
                settings.McpEnabled, settings.McpPort, settings.McpApprovalMode, [.. settings.McpAllowedTools],
                settings.SuppressWhatsNew, settings.LastWhatsNewVersion),
            new([.. session.OpenFiles], [.. session.Connections], session.MainWindow, session.TreeWidth)), ApplicationKind);
    }

    public void SaveConnection(string path, ConnectionFileData data) => SaveConnection(path, data, createNew: false);

    public void CreateConnection(string path, ConnectionFileData data) => SaveConnection(path, data, createNew: true);

    private void SaveConnection(string path, ConnectionFileData data, bool createNew)
    {
        ArgumentNullException.ThrowIfNull(data);
        ConnectionDocument document = data.Document;
        ConnectionFileDto dto = new(CurrentVersion, ConnectionKind, document.Id, document.Name, document.Overrides,
            [.. document.Profiles], [.. data.Secrets.Select(ToDto)], [.. document.Groups], [.. data.HostKeys.Select(ToDto)]);
        Save(path, dto, ConnectionKind, createNew);
    }

    private static JsonNode Read(string path, string expectedKind)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string json = File.ReadAllText(path);
        JsonDocumentOptions documentOptions = new() { MaxDepth = MaxJsonDepth };
        using JsonDocument document = JsonDocument.Parse(json, documentOptions);
        CheckDuplicates(document.RootElement);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("version", out JsonElement versionElement)
            || versionElement.ValueKind != JsonValueKind.Number || !versionElement.TryGetInt32(out int version) || version < 1)
        {
            throw new JsonException("A positive numeric file version is required.");
        }

        if (version > CurrentVersion)
        {
            throw new UnsupportedFileVersionException(path, version, CurrentVersion);
        }

        if (!root.TryGetProperty("kind", out JsonElement kind) || kind.ValueKind != JsonValueKind.String || kind.GetString() != expectedKind)
        {
            throw new JsonException($"Expected a {expectedKind} file.");
        }

        return JsonNode.Parse(json, documentOptions: documentOptions) ?? throw new JsonException("An object is required.");
    }

    private static void CheckDuplicates(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            HashSet<string> names = [with(StringComparer.Ordinal)];
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (!names.Add(property.Name))
                {
                    throw new JsonException($"Duplicate property '{property.Name}'.");
                }

                CheckDuplicates(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement child in element.EnumerateArray())
            {
                if (child.ValueKind == JsonValueKind.Null)
                {
                    throw new JsonException("Array elements cannot be null.");
                }

                CheckDuplicates(child);
            }
        }
    }

    private T Deserialize<T>(JsonNode node) => node.Deserialize<T>(options) ?? throw new JsonException("File data cannot be null.");

    private void ValidateModels(JsonNode node, bool connection)
    {
        JsonObject root = RequireObject(node);
        ValidateSettings(root[connection ? "overrides" : "defaults"]);
        foreach (JsonNode? profile in RequireArray(root["profiles"]))
        {
            RequireModel(profile, typeof(CredentialProfile));
        }
        if (root.ContainsKey("hostKeys"))
        {
            foreach (JsonNode? hostKey in RequireArray(root["hostKeys"]))
            {
                RequireModel(hostKey, typeof(HostKeyDto));
            }
        }

        if (!connection)
        {
            return;
        }

        foreach (JsonNode? groupNode in RequireArray(root["groups"]))
        {
            ValidateGroup(groupNode);
        }
    }

    private void ValidateGroup(JsonNode? node)
    {
        JsonObject group = RequireModel(node, typeof(ConnectionGroup));
        ValidateSettings(group["overrides"]);
        foreach (JsonNode? entryNode in RequireArray(group["entries"]))
        {
            JsonObject entry = RequireModel(entryNode, typeof(ConnectionEntry));
            ValidateSettings(entry["overrides"]);
        }
        if (group.ContainsKey("groups"))
        {
            foreach (JsonNode? child in RequireArray(group["groups"]))
            {
                ValidateGroup(child);
            }
        }
    }

    private void ValidateSettings(JsonNode? node)
    {
        JsonObject settings = RequireModel(node, typeof(SettingsOverrides));
        foreach (JsonNode? sectionNode in RequireArray(settings["sections"]))
        {
            JsonObject section = RequireObject(sectionNode);
            if (section["kind"] is not JsonValue kind || !kind.TryGetValue(out string? name))
            {
                throw new JsonException("A settings section kind is required.");
            }

            RequireModel(section["value"], SectionType(name));
        }
    }

    private static Type SectionType(string? kind) => kind switch
    {
        "rdp-connection" => typeof(RdpConnectionSettings),
        "rdp-gateway" => typeof(RdpGatewaySettings),
        "rdp-local-resources" => typeof(RdpLocalResourcesSettings),
        "rdp-security" => typeof(RdpSecuritySettings),
        "mcp-access" => typeof(McpAccessSettings),
        "ssh-connection" => typeof(SshConnectionSettings),
        "powershell-remoting" => typeof(PowerShellRemotingSettings),
        "secret-protection" => typeof(SecretProtectionSettings),
        _ => throw new JsonException($"Unsupported settings section '{kind}'.")
    };

    private JsonObject RequireModel(JsonNode? node, Type type)
    {
        JsonObject obj = RequireObject(node);
        foreach (JsonPropertyInfo property in options.GetTypeInfo(type).Properties)
        {
            if (!obj.TryGetPropertyValue(property.Name, out JsonNode? value))
            {
                if ((type == typeof(CredentialProfile) && property.Name == "laps") ||
                    (type == typeof(ConnectionGroup) && (property.Name == "color" || property.Name == "groups")) ||
                    (type == typeof(RdpConnectionSettings) && property.Name == "connectToAdministerServer") ||
                    (type == typeof(RdpGatewaySettings) && property.Name == "directSecret"))
                {
                    continue;
                }

                throw new JsonException($"Missing required property '{property.Name}' in {type.Name}.");
            }
            if (value is null && (!property.IsGetNullable ||
                (property.PropertyType.IsValueType && Nullable.GetUnderlyingType(property.PropertyType) is null)))
            {
                throw new JsonException($"Property '{property.Name}' in {type.Name} cannot be null.");
            }
        }
        return obj;
    }

    private static JsonObject RequireObject(JsonNode? node) => node as JsonObject ?? throw new JsonException("An object is required.");
    private static JsonArray RequireArray(JsonNode? node) => node as JsonArray ?? throw new JsonException("An array is required.");

    private void Save<T>(string path, T data, string kind, bool createNew = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string fullPath = Path.GetFullPath(path);
        if (!createNew && File.Exists(fullPath))
        {
            // Refuse to overwrite incompatible, malformed, or different-kind files.
            if (kind == ConnectionKind)
            {
                _ = LoadConnection(fullPath);
            }
            else
            {
                _ = LoadApplication(fullPath);
            }
        }
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(data, options);
        string directory = Path.GetDirectoryName(fullPath)!;
        string temporary = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (FileStream stream = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, fullPath, overwrite: !createNew);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    private static SecretDto ToDto(ProtectedSecret value) => new(value.Reference, value.Kind, value.Name, value.ProviderId,
        value.GetCiphertext(), value.Username, value.Domain, value.PrivateKeyPath, value.HasPassphrase);
    private static ProtectedSecret FromDto(SecretDto value) => new(value.Reference, value.Kind, value.Name, value.ProviderId,
        value.Ciphertext, value.Username, value.Domain, value.PrivateKeyPath, value.HasPassphrase);
    private static HostKeyDto ToDto(SshHostKey value) => new(value.Host, value.Port, value.Algorithm, value.GetKey());
    private static SshHostKey FromDto(HostKeyDto value) => new(value.Host, value.Port, value.Algorithm, value.Key);

    private sealed class SettingsSectionConverter : JsonConverter<SettingsSection>
    {
        public override SettingsSection Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            SectionDto section = JsonSerializer.Deserialize<SectionDto>(ref reader, options)
                ?? throw new JsonException("Settings section cannot be null.");
            return section.Value.Deserialize(SectionType(section.Kind), options) as SettingsSection
                ?? throw new JsonException("Settings section value cannot be null.");
        }

        public override void Write(Utf8JsonWriter writer, SettingsSection value, JsonSerializerOptions options)
        {
            string kind = value switch
            {
                RdpConnectionSettings => "rdp-connection",
                RdpGatewaySettings => "rdp-gateway",
                RdpLocalResourcesSettings => "rdp-local-resources",
                RdpSecuritySettings => "rdp-security",
                McpAccessSettings => "mcp-access",
                SshConnectionSettings => "ssh-connection",
                PowerShellRemotingSettings => "powershell-remoting",
                SecretProtectionSettings => "secret-protection",
                _ => throw new NotSupportedException($"Settings section '{value.GetType().FullName}' cannot be saved.")
            };
            SectionDto section = new(kind, JsonSerializer.SerializeToElement(value, value.GetType(), options));
            JsonSerializer.Serialize(writer, section, options);
        }
    }
}
