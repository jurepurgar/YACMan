using System.Xml;
using YACMan.Core.ConnectionSettings.Rdp;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Import;
using YACMan.Core.Secrets;
using YACMan.Core.Storage;
using Xunit;

namespace YACMan.Core.Tests;

public sealed class RdgImportTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "YACManRdgTests-" + Guid.NewGuid().ToString("N"));

    public RdgImportTests() => Directory.CreateDirectory(directory);
    public void Dispose() => Directory.Delete(directory, recursive: true);

    private RdgImportResult Read(string xml)
    {
        string path = Path.Combine(directory, "source.rdg");
        File.WriteAllText(path, xml);
        RdgImportResult result = RdgImporter.Read(path);
        Assert.Equal(xml, File.ReadAllText(path));
        return result;
    }

    [Fact]
    public void CurrentSchemaImportsHierarchyInheritanceAndCredentialsWithoutPassword()
    {
        RdgImportResult result = Read("""
            <RDCMan schemaVersion="3"><file>
              <properties><name>Test file</name></properties>
              <logonCredentials inherit="None"><profileName scope="Local">Custom</profileName><userName>alice</userName><domain>corp</domain><password>not-to-copy</password></logonCredentials>
              <connectionSettings inherit="None"><port>3391</port><startProgram>shell</startProgram><workingDir>C:\work</workingDir><loadBalanceInfo>cookie</loadBalanceInfo><connectToConsole>True</connectToConsole></connectionSettings>
              <group><properties><name>Parent</name></properties>
                <group><properties><name>Child</name></properties>
                  <server><properties><name>host.example</name><displayName>Display</displayName><comment>notes</comment></properties>
                    <logonCredentials inherit="FromParent"/><connectionSettings inherit="FromParent"/>
                  </server>
                </group>
                <server><properties><name>peer</name></properties></server>
              </group>
              <server><properties><name>root-host</name></properties></server>
            </file></RDCMan>
            """);

        ConnectionDocument doc = result.Data.Document;
        Assert.Equal("Test file", doc.Name);
        Assert.Equal(4, result.GroupCount);
        Assert.Equal(3, result.ServerCount);
        ConnectionGroup parent = doc.Groups[0];
        ConnectionEntry server = Assert.Single(parent.Groups[0].Entries);
        Assert.Equal("host.example", server.Host);
        Assert.Equal("Display", server.Name);
        Assert.Equal("notes", server.Notes);
        Assert.Equal("peer", Assert.Single(parent.Groups[1].Entries).Host);
        Assert.Equal("root-host", Assert.Single(doc.Groups[1].Entries).Host);
        ConnectionWorkspace workspace = new([doc]);
        Assert.Equal(3391, workspace.ResolveSection<RdpConnectionSettings>(doc.Id, server.Id)!.Value.Port);
        Assert.Equal("shell", doc.Overrides.GetSection<RdpConnectionSettings>()!.StartProgram);
        Assert.Equal("C:\\work", doc.Overrides.GetSection<RdpConnectionSettings>()!.WorkingDirectory);
        Assert.Equal("cookie", doc.Overrides.GetSection<RdpConnectionSettings>()!.LoadBalanceInfo);
        Assert.True(doc.Overrides.GetSection<RdpConnectionSettings>()!.ConnectToAdministerServer);
        ProtectedSecret secret = Assert.Single(result.Data.Secrets);
        Assert.Equal("alice", secret.Username);
        Assert.Equal("corp", secret.Domain);
        Assert.Null(secret.GetCiphertext());
        Assert.Equal(secret.Reference, workspace.ResolveCredentials(doc.Id, server.Id)!.Value.DirectSecret);
        Assert.DoesNotContain(result.Warnings, warning => warning.Contains("connectToConsole"));
        Assert.Contains(result.Warnings, warning => warning.Contains("password"));
        Assert.Contains(result.Warnings, warning => warning.Contains("never imported") && warning.Contains("certificates"));
        Assert.DoesNotContain(result.Warnings, warning => warning.Contains("not-to-copy"));

        string output = Path.Combine(directory, "converted.json");
        new JsonFileStorage().CreateConnection(output, result.Data);
        Assert.DoesNotContain("not-to-copy", File.ReadAllText(output));
        ConnectionFileData loaded = new JsonFileStorage().LoadConnection(output);
        Assert.Equal("alice", Assert.Single(loaded.Secrets).Username);
        Assert.Equal("host.example", loaded.Document.FindEntry(server.Id).Host);
    }

    [Fact]
    public void LegacySchemaAndProfileReferencesAreRetainedSafely()
    {
        RdgImportResult result = Read("""
            <RDCMan schemaVersion="1"><version>2.2</version><file>
              <properties><name>Legacy</name><connectionSettings inherit="None"><port>3390</port></connectionSettings></properties>
              <group><properties><name>Servers</name></properties>
                <server><name>one</name><logonCredentials inherit="None"><profileName scope="Global">Operators</profileName></logonCredentials></server>
                <server><name>two</name><logonCredentials inherit="None"><profileName scope="Global">Operators</profileName></logonCredentials></server>
              </group>
            </file></RDCMan>
            """);
        ConnectionDocument doc = result.Data.Document;
        CredentialProfile profile = Assert.Single(doc.Profiles);
        Assert.Equal("Operators (Global)", profile.Name);
        Assert.Null(profile.Secret);
        ConnectionEntry[] entries = [.. Assert.Single(doc.Groups).Entries];
        Assert.All(entries, entry => Assert.Equal(profile.Id, entry.Overrides.Credentials!.Reference!.ProfileId));
        Assert.Equal(3390, doc.Overrides.GetSection<RdpConnectionSettings>()!.Port);
        Assert.Contains(result.Warnings, warning => warning.Contains("needs configuration"));
    }

    [Theory]
    [InlineData("<RDCMan schemaVersion='4'><file/></RDCMan>")]
    [InlineData("<RDCMan><file><properties><name>x</name></properties><connectionSettings><connectToConsole>yes</connectToConsole></connectionSettings></file></RDCMan>")]
    [InlineData("<other/>")]
    [InlineData("<RDCMan><file><properties><name>x</name></properties><server><properties/></server></file></RDCMan>")]
    [InlineData("<RDCMan><file><properties><name>x</name></properties><connectionSettings inherit='None'><port>0</port></connectionSettings></file></RDCMan>")]
    [InlineData("<RDCMan><file><properties><name>x</name><connectionSettings/></properties><connectionSettings/></file></RDCMan>")]
    [InlineData("<RDCMan><file><properties><name>x</name></properties><logonCredentials inherit='Unknown'/></file></RDCMan>")]
    public void InvalidFilesAreRejected(string xml) => Assert.Throws<InvalidDataException>(() => Read(xml));

    [Fact]
    public void DisabledInheritanceReadsExplicitValues()
    {
        RdgImportResult result = Read("<RDCMan><file><properties><name>x</name></properties><connectionSettings inherit='Disabled'><port>3392</port></connectionSettings></file></RDCMan>");
        Assert.Equal(3392, result.Data.Document.Overrides.GetSection<RdpConnectionSettings>()!.Port);
    }

    [Fact]
    public void ExplicitlyDisabledGatewayOverridesParentWithoutImportingCredentials()
    {
        RdgImportResult result = Read("""
            <RDCMan><file><properties><name>x</name></properties>
              <group><properties><name>Group</name></properties>
                <gatewaySettings inherit="None"><enabled>False</enabled><hostName>gateway</hostName><password>private</password></gatewaySettings>
                <server><properties><name>host</name></properties><gatewaySettings inherit="FromParent"/></server>
              </group>
            </file></RDCMan>
            """);
        ConnectionDocument file = result.Data.Document;
        ConnectionGroup group = Assert.Single(file.Groups);
        ConnectionEntry server = Assert.Single(group.Entries);
        RdpGatewaySettings parentGateway = new(RdpGatewayUsage.Always, "other-gateway");
        ConnectionWorkspace workspace = new([file], new([parentGateway]));
        Assert.Equal(RdpGatewayUsage.Never, workspace.ResolveSection(file.Id, server.Id, parentGateway).Value.Usage);
        Assert.Empty(result.Data.Secrets);
        Assert.Contains(result.Warnings, warning => warning.Contains("disabled gateway"));
        Assert.DoesNotContain(result.Warnings, warning => warning.Contains("private"));
        string output = Path.Combine(directory, "disabled-gateway.json");
        new JsonFileStorage().CreateConnection(output, result.Data);
        Assert.DoesNotContain("private", File.ReadAllText(output));
        ConnectionFileData loaded = new JsonFileStorage().LoadConnection(output);
        Assert.Equal(RdpGatewayUsage.Never, Assert.Single(loaded.Document.Groups).Overrides.GetSection<RdpGatewaySettings>()!.Usage);
    }

    [Theory]
    [InlineData("False", RdpGatewayUsage.Always)]
    [InlineData("True", RdpGatewayUsage.Detect)]
    public void EnabledGatewayImportsSeparatePasswordAndInheritanceWithoutPassword(string bypass, RdpGatewayUsage usage)
    {
        RdgImportResult result = Read($"""
            <RDCMan schemaVersion="1"><file><properties><name>x</name>
              <gatewaySettings inherit="None"><enabled>True</enabled><hostName>gateway.example</hostName>
                <logonMethod>0</logonMethod><localBypass>{bypass}</localBypass><credSharing>False</credSharing>
                <userName>alice</userName><domain>corp</domain><password storeAsClearText="True">private-value</password>
              </gatewaySettings></properties>
              <group><properties><name>Group</name></properties><server><name>host</name><gatewaySettings inherit="FromParent"/></server></group>
            </file></RDCMan>
            """);
        ConnectionDocument file = result.Data.Document;
        ConnectionEntry server = Assert.Single(Assert.Single(file.Groups).Entries);
        RdpGatewaySettings gateway = new ConnectionWorkspace([file]).ResolveSection(file.Id, server.Id, RdpGatewaySettings.Default).Value;
        Assert.Equal(usage, gateway.Usage);
        Assert.Equal("gateway.example", gateway.Hostname);
        Assert.Equal(RdpGatewayCredentials.DirectPassword, gateway.Credentials);
        ProtectedSecret secret = Assert.Single(result.Data.Secrets);
        Assert.Equal(gateway.DirectSecret, secret.Reference);
        Assert.Equal(file.Id, secret.Reference.FileId);
        Assert.Equal(SecretKind.UsernamePassword, secret.Kind);
        Assert.Equal("alice", secret.Username);
        Assert.Equal("corp", secret.Domain);
        Assert.Null(secret.GetCiphertext());
        Assert.Contains(result.Warnings, warning => warning.Contains("gateway password was not imported"));
        Assert.DoesNotContain(result.Warnings, warning => warning.Contains("private-value"));
        string output = Path.Combine(directory, "gateway.json");
        JsonFileStorage storage = new();
        storage.CreateConnection(output, result.Data);
        Assert.DoesNotContain("private-value", File.ReadAllText(output));
        Assert.Equal(gateway, storage.LoadConnection(output).Document.Overrides.GetSection<RdpGatewaySettings>());
    }

    [Theory]
    [InlineData("0", "True", RdpGatewayCredentials.Connection)]
    [InlineData("1", "False", RdpGatewayCredentials.SmartCard)]
    public void EnabledGatewayImportsSharedOrSmartCardCredentials(string method, string sharing, RdpGatewayCredentials expected)
    {
        RdgImportResult result = Read($"""
            <RDCMan><file><properties><name>x</name></properties>
              <gatewaySettings><enabled>True</enabled><hostName>gateway</hostName><logonMethod>{method}</logonMethod>
                <localBypass>False</localBypass><credSharing>{sharing}</credSharing></gatewaySettings>
            </file></RDCMan>
            """);
        RdpGatewaySettings gateway = result.Data.Document.Overrides.GetSection<RdpGatewaySettings>()!;
        Assert.Equal(RdpGatewayUsage.Always, gateway.Usage);
        Assert.Equal(expected, gateway.Credentials);
        Assert.Empty(result.Data.Secrets);
    }

    [Theory]
    [InlineData("<enabled>yes</enabled>")]
    [InlineData("<enabled>True</enabled><localBypass>yes</localBypass>")]
    [InlineData("<enabled>True</enabled><credSharing>yes</credSharing>")]
    public void InvalidGatewayBooleanIsRejected(string values)
    {
        Assert.Throws<InvalidDataException>(() => Read($"<RDCMan><file><properties><name>x</name></properties><gatewaySettings>{values}</gatewaySettings></file></RDCMan>"));
    }

    [Theory]
    [InlineData("<logonMethod>4</logonMethod><localBypass>False</localBypass><credSharing>False</credSharing>")]
    [InlineData("<logonMethod>0</logonMethod><localBypass>False</localBypass><credSharing>False</credSharing>")]
    [InlineData("<logonMethod>1</logonMethod><localBypass>False</localBypass><credSharing>True</credSharing>")]
    [InlineData("<logonMethod>0</logonMethod><credSharing>True</credSharing>")]
    [InlineData("<logonMethod>0</logonMethod><localBypass>False</localBypass><credSharing>True</credSharing><profileName>Unknown</profileName>")]
    public void UnsupportedGatewayIsNotImportedAndIsReported(string settings)
    {
        RdgImportResult result = Read($"<RDCMan><file><properties><name>x</name></properties><gatewaySettings><enabled>True</enabled><hostName>gateway</hostName>{settings}</gatewaySettings></file></RDCMan>");
        Assert.Null(result.Data.Document.Overrides.GetSection<RdpGatewaySettings>());
        Assert.Empty(result.Data.Secrets);
        Assert.Contains(result.Warnings, warning => warning.Contains("gatewaySettings") && warning.Contains("not imported"));
    }

    [Fact]
    public void DtdAndExternalEntitiesAreRejected()
    {
        Assert.Throws<XmlException>(() => Read("<!DOCTYPE RDCMan [<!ENTITY x SYSTEM 'file:///secret'>]><RDCMan><file><properties><name>&x;</name></properties></file></RDCMan>"));
    }

    [Fact]
    public void ExcessiveGroupDepthIsRejected()
    {
        string group = "<group><properties><name>x</name></properties>";
        string xml = "<RDCMan><file><properties><name>x</name></properties>" + string.Concat(Enumerable.Repeat(group, 101)) +
            string.Concat(Enumerable.Repeat("</group>", 101)) + "</file></RDCMan>";
        Assert.Throws<InvalidDataException>(() => Read(xml));
    }

    [Fact]
    public void ExplicitUnsupportedSettingsAreReported()
    {
        RdgImportResult result = Read("""
            <RDCMan schemaVersion="3"><file><properties><name>x</name></properties>
              <gatewaySettings inherit="None"><password>private</password></gatewaySettings>
              <localResources inherit="None"><redirectDrives>True</redirectDrives></localResources>
              <customExtension>secret-value</customExtension>
            </file></RDCMan>
            """);
        Assert.Contains(result.Warnings, warning => warning.Contains("gatewaySettings"));
        Assert.Contains(result.Warnings, warning => warning.Contains("localResources"));
        Assert.Contains(result.Warnings, warning => warning.Contains("customExtension"));
        Assert.DoesNotContain(result.Warnings, warning => warning.Contains("private") || warning.Contains("secret-value"));
    }
}
