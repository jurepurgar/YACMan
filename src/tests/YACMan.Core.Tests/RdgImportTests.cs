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
        ConnectionEntry[] entries = Assert.Single(doc.Groups).Entries.ToArray();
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
