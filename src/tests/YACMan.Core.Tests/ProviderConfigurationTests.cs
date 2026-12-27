using System.Text.Json;
using System.Text.Json.Nodes;
using YACMan.Abstractions.Secrets;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;
using YACMan.Core.Storage;
using Xunit;

namespace YACMan.Core.Tests;

public sealed class ProviderConfigurationTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "YACManProviderConfig-" + Guid.NewGuid().ToString("N"));
    private readonly JsonFileStorage storage = new();
    private sealed record ComplexConfiguration(string Endpoint, string Key, int Revision);

    public ProviderConfigurationTests() => Directory.CreateDirectory(directory);
    public void Dispose() => Directory.Delete(directory, recursive: true);

    [Fact]
    public void StructuredConfigurationsRoundTripAndUnknownProvidersArePreserved()
    {
        string path = Path.Combine(directory, "application.json");
        ProviderConfiguration configuration = ProviderConfiguration.Create(new ComplexConfiguration("endpoint", "key", 3));
        ProviderConfiguration future = new(7, JsonSerializer.SerializeToElement(new { nested = new { enabled = true }, items = new[] { 1, 2 } }));
        SecretProtectionSettings section = new(new Dictionary<string, ProviderConfiguration>
        {
            ["known"] = configuration,
            ["future-provider"] = future
        });
        storage.SaveApplication(path, new(new(new SettingsOverrides([section]), [], []), new([])));
        ApplicationData loaded = storage.LoadApplication(path);
        SecretProtectionSettings restored = loaded.Settings.Defaults.GetSection<SecretProtectionSettings>()!;
        Assert.Equal(new ComplexConfiguration("endpoint", "key", 3), restored.GetConfiguration("known")!.Read<ComplexConfiguration>());
        Assert.True(future.HasSameValue(restored.GetConfiguration("future-provider")));
        Assert.Throws<SecretProtectionException>(() => restored.GetConfiguration("future-provider")!.Read<ComplexConfiguration>());
        storage.SaveApplication(path, loaded);
        Assert.True(future.HasSameValue(storage.LoadApplication(path).Settings.Defaults.GetSection<SecretProtectionSettings>()!.GetConfiguration("future-provider")));
    }

    [Theory]
    [InlineData("\"string-configuration\"")]
    [InlineData("{}")]
    [InlineData("{\"version\":0,\"data\":{}}")]
    [InlineData("{\"version\":1,\"data\":null}")]
    [InlineData("{\"version\":1,\"data\":{},\"extra\":true}")]
    public void MalformedConfigurationEnvelopeCannotBeOverwritten(string json)
    {
        string path = Path.Combine(directory, "invalid.json");
        SecretProtectionSettings section = new(new Dictionary<string, ProviderConfiguration>
        {
            ["provider"] = ProviderConfiguration.Create(new ComplexConfiguration("endpoint", "key", 1))
        });
        ApplicationData data = new(new(new SettingsOverrides([section]), [], []), new([]));
        storage.SaveApplication(path, data);
        JsonNode node = JsonNode.Parse(File.ReadAllText(path))!;
        node["settings"]!["defaults"]!["sections"]![0]!["value"]!["configurations"]!["provider"] = JsonNode.Parse(json);
        string invalid = node.ToJsonString();
        File.WriteAllText(path, invalid);
        Assert.Throws<JsonException>(() => storage.LoadApplication(path));
        Assert.Throws<JsonException>(() => storage.SaveApplication(path, data));
        Assert.Equal(invalid, File.ReadAllText(path));
    }
}
