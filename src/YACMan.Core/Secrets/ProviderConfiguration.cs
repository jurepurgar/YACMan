using System.Text.Json;
using System.Text.Json.Serialization;
using YACMan.Abstractions.Secrets;

namespace YACMan.Core.Secrets;

[JsonConverter(typeof(ProviderConfigurationConverter))]
public sealed class ProviderConfiguration
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false
    };

    public ProviderConfiguration(int version, JsonElement data)
    {
        if (version < 1 || data.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("Invalid provider configuration envelope.");
        }
        Version = version;
        Data = data.Clone();
    }

    public int Version { get; }
    public JsonElement Data { get; }

    public static ProviderConfiguration Create<T>(T configuration) where T : notnull
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return new(1, JsonSerializer.SerializeToElement(configuration, Options));
    }

    public T Read<T>() => (T)Read(typeof(T));

    public object Read(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (Version != 1)
        {
            throw new SecretProtectionException($"Unsupported provider configuration version {Version}.");
        }
        try
        {
            return Data.Deserialize(type, Options) ?? throw new SecretProtectionException("Provider configuration cannot be null.");
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException or NotSupportedException)
        {
            throw new SecretProtectionException("Provider configuration is invalid.", exception);
        }
    }

    public bool HasSameValue(ProviderConfiguration? other) =>
        other is not null && Version == other.Version && JsonElement.DeepEquals(Data, other.Data);
}

public sealed class ProviderConfigurationConverter : JsonConverter<ProviderConfiguration>
{
    public override ProviderConfiguration Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using JsonDocument document = JsonDocument.ParseValue(ref reader);
        JsonElement element = document.RootElement;
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty("version", out JsonElement version) ||
            version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int number) || number < 1 || !element.TryGetProperty("data", out JsonElement data) ||
            data.ValueKind != JsonValueKind.Object || element.EnumerateObject().Count() != 2)
        {
            throw new JsonException("Invalid provider configuration envelope.");
        }
        return new(number, data);
    }

    public override void Write(Utf8JsonWriter writer, ProviderConfiguration value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteNumber("version", value.Version);
        writer.WritePropertyName("data");
        value.Data.WriteTo(writer);
        writer.WriteEndObject();
    }
}
