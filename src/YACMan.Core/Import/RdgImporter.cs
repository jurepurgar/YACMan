using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using YACMan.Core.ConnectionSettings.Rdp;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;
using YACMan.Core.Storage;

namespace YACMan.Core.Import;

public sealed record RdgImportResult(ConnectionFileData Data, IReadOnlyList<string> Warnings, int GroupCount, int ServerCount);

public sealed class RdgImporter
{
    private const int MaxGroupDepth = 100;
    private readonly List<string> warnings = [];
    private readonly List<ProtectedSecret> secrets = [];
    private readonly Dictionary<(string Scope, string Name), CredentialProfile> profiles = [];
    private Guid fileId;
    private int groupCount;
    private int serverCount;

    public static RdgImportResult Read(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using XmlReader reader = XmlReader.Create(path, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 16 * 1024 * 1024
        });
        XDocument xml = XDocument.Load(reader);
        return new RdgImporter().Convert(xml, Path.GetFileNameWithoutExtension(path));
    }

    private RdgImportResult Convert(XDocument xml, string fallbackName)
    {
        XElement root = xml.Root ?? throw new InvalidDataException("The RDG file is empty.");
        if (root.Name != "RDCMan" || (string?)root.Attribute("schemaVersion") is not (null or "1" or "2" or "3"))
        {
            throw new InvalidDataException("This is not a supported RDCMan schema version 1, 2 or 3 file.");
        }
        XElement file = Single(root, "file", required: true)!;
        WarnUnknown(root, "RDG", "version", "file");
        XElement properties = Single(file, "properties", required: true)!;
        string name = OptionalText(properties, "name") ?? fallbackName;
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new InvalidDataException("The RDG file must have a name.");
        }
        fileId = Guid.NewGuid();
        SettingsOverrides settings = ReadSettings(file, properties, "File");
        WarnProperties(properties, "File");
        List<ConnectionGroup> groups = [.. file.Elements("group").Select(group => ReadGroup(group, 1))];
        List<ConnectionEntry> entries = [.. file.Elements("server").Select(ReadServer)];
        if (entries.Count > 0)
        {
            groups.Add(new ConnectionGroup(Guid.NewGuid(), "Imported servers", entries));
            groupCount++;
            warnings.Add("File: servers directly under the file were placed in an 'Imported servers' group.");
        }
        WarnNode(file, "File", "properties", "group", "server");
        warnings.Add("Saved secrets are never imported from RDCMan files, including secrets protected with certificates. Enter them again in YACMan.");
        warnings.Add("RDCMan application-wide defaults are not stored in the RDG file; YACMan global defaults apply where settings are inherited.");
        ConnectionDocument document = new(fileId, name, groups, settings, profiles.Values);
        return new(new ConnectionFileData(document, secrets), Array.AsReadOnly(warnings.ToArray()), groupCount, serverCount);
    }

    private ConnectionGroup ReadGroup(XElement element, int depth)
    {
        if (depth > MaxGroupDepth)
        {
            throw new InvalidDataException($"The RDG group hierarchy exceeds {MaxGroupDepth} levels.");
        }
        XElement properties = Single(element, "properties", required: true)!;
        string name = RequiredText(properties, "name");
        string location = $"Group '{name}'";
        SettingsOverrides settings = ReadSettings(element, properties, location);
        WarnProperties(properties, location);
        List<ConnectionGroup> groups = [.. element.Elements("group").Select(child => ReadGroup(child, depth + 1))];
        List<ConnectionEntry> entries = [.. element.Elements("server").Select(ReadServer)];
        if (groups.Count > 0 && entries.Count > 0)
        {
            groups.Add(new ConnectionGroup(Guid.NewGuid(), "Imported servers", entries));
            groupCount++;
            entries.Clear();
            warnings.Add($"{location}: servers were placed in an 'Imported servers' subgroup because this group also contains groups.");
        }
        WarnNode(element, location, "properties", "group", "server");
        groupCount++;
        return new(Guid.NewGuid(), name, entries, settings, groups: groups);
    }

    private ConnectionEntry ReadServer(XElement element)
    {
        XElement properties = Single(element, "properties") ?? element;
        string host = RequiredText(properties, "name");
        string name = OptionalText(properties, "displayName") ?? host;
        string location = $"Server '{name}'";
        SettingsOverrides settings = ReadSettings(element, properties, location);
        string? notes = OptionalText(properties, "comment");
        if (properties != element)
        {
            WarnUnknown(properties, location + " properties", "name", "displayName", "comment", "expanded");
        }

        WarnNode(element, location, "properties", "name", "displayName", "comment");
        serverCount++;
        return new(Guid.NewGuid(), name, ConnectionType.Rdp, host, settings, notes);
    }

    private SettingsOverrides ReadSettings(XElement parent, XElement properties, string location)
    {
        List<SettingsSection> sections = [];
        ProfileSelection? credentials = null;
        XElement? connection = Setting(parent, properties, "connectionSettings");
        if (connection is not null && !Inherits(connection, location))
        {
            string? portText = OptionalText(connection, "port");
            if (portText is not null && (!int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed) || parsed is < 1 or > 65535))
            {
                throw new InvalidDataException($"{location}: the RDP port is invalid.");
            }
            int port = portText is null ? RdpConnectionSettings.DefaultPort : int.Parse(portText, CultureInfo.InvariantCulture);
            string? connectToConsoleText = OptionalText(connection, "connectToConsole");
            if (connectToConsoleText is not null && !bool.TryParse(connectToConsoleText, out _))
            {
                throw new InvalidDataException($"{location}: 'connectToConsole' must be 'True' or 'False'.");
            }
            bool connectToAdministerServer = bool.TryParse(connectToConsoleText, out bool connectToAdmin) && connectToAdmin;
            sections.Add(new RdpConnectionSettings(port, OptionalText(connection, "startProgram"),
                OptionalText(connection, "workingDir"), OptionalText(connection, "loadBalanceInfo"), connectToAdministerServer));
            WarnUnknown(connection, location + " connection settings", "port", "startProgram", "workingDir", "loadBalanceInfo", "connectToConsole");
        }
        XElement? logon = Setting(parent, properties, "logonCredentials");
        if (logon is not null && !Inherits(logon, location))
        {
            string? profile = OptionalText(logon, "profileName");
            string? username = OptionalText(logon, "userName");
            string? domain = OptionalText(logon, "domain");
            if (profile is not null && !profile.Equals("Custom", StringComparison.OrdinalIgnoreCase))
            {
                string scope = (string?)logon.Element("profileName")?.Attribute("scope") ?? "Unknown";
                var key = (scope, profile);
                if (!profiles.TryGetValue(key, out CredentialProfile? placeholder))
                {
                    placeholder = new CredentialProfile(Guid.NewGuid(), $"{profile} ({scope})");
                    profiles.Add(key, placeholder);
                }
                credentials = new(new ProfileReference(placeholder.Id, fileId));
                warnings.Add($"{location}: credential profile '{profile}' ({scope}) needs configuration before connecting; its password was not imported.");
            }
            else if (username is not null)
            {
                SecretReference reference = new(Guid.NewGuid(), fileId);
                secrets.Add(new ProtectedSecret(reference, SecretKind.UsernamePassword, $"Imported credentials - {location}",
                    username: username, domain: domain));
                credentials = new(null, reference);
                warnings.Add($"{location}: password was not imported; it will be requested when connecting.");
            }
            else
            {
                credentials = new(null);
                if (domain is not null || logon.Element("password") is { IsEmpty: false })
                {
                    warnings.Add($"{location}: credentials were not imported because no username was present.");
                }
            }
            WarnUnknown(logon, location + " credentials", "profileName", "userName", "domain", "password");
        }
        XElement? gateway = Setting(parent, properties, "gatewaySettings");
        if (gateway is not null && !Inherits(gateway, location))
        {
            string? enabled = OptionalText(gateway, "enabled");
            bool useGateway = false;
            if (enabled is not null && !bool.TryParse(enabled, out useGateway))
            {
                throw new InvalidDataException($"{location}: gateway 'enabled' must be 'True' or 'False'.");
            }
            if (enabled is not null && !useGateway)
            {
                sections.Add(RdpGatewaySettings.Default);
                if (gateway.Elements().Any(child => child.Name != "enabled") ||
                    gateway.Attributes().Any(attribute => attribute.Name != "inherit") ||
                    gateway.Element("enabled")!.HasAttributes)
                {
                    warnings.Add($"{location}: the disabled gateway was imported, but its other settings were not imported.");
                }
            }
            else if (useGateway)
            {
                RdpGatewaySettings? imported = ReadGateway(gateway, location);
                if (imported is not null)
                {
                    sections.Add(imported);
                }
            }
            else
            {
                warnings.Add($"{location}: 'gatewaySettings' was not imported; review the applicable YACMan settings.");
            }
        }
        foreach (string section in new[] { "remoteDesktop", "localResources", "securitySettings", "displaySettings" })
        {
            XElement? value = Setting(parent, properties, section);
            if (value is not null && !Inherits(value, location))
            {
                warnings.Add($"{location}: '{section}' was not imported; review the applicable YACMan settings.");
            }
        }
        return new SettingsOverrides(sections, credentials);
    }

    private RdpGatewaySettings? ReadGateway(XElement gateway, string location)
    {
        string? hostname = OptionalText(gateway, "hostName");
        string? logonMethod = OptionalText(gateway, "logonMethod");
        string? bypassText = OptionalText(gateway, "localBypass");
        string? sharingText = OptionalText(gateway, "credSharing");
        string? username = OptionalText(gateway, "userName");
        string? domain = OptionalText(gateway, "domain");
        XElement? password = Single(gateway, "password");
        WarnUnknown(gateway, location + " gateway settings", "enabled", "hostName", "logonMethod", "localBypass", "credSharing", "userName", "domain", "password");
        if (bypassText is not null && !bool.TryParse(bypassText, out _))
        {
            throw new InvalidDataException($"{location}: gateway 'localBypass' must be 'True' or 'False'.");
        }
        if (sharingText is not null && !bool.TryParse(sharingText, out _))
        {
            throw new InvalidDataException($"{location}: gateway 'credSharing' must be 'True' or 'False'.");
        }
        if (hostname is null || bypassText is null || sharingText is null || logonMethod is not ("0" or "1") ||
            (logonMethod == "1" && bool.Parse(sharingText)) ||
            (logonMethod == "0" && !bool.Parse(sharingText) && username is null) ||
            gateway.Element("profileName") is not null)
        {
            warnings.Add($"{location}: 'gatewaySettings' was not imported because its hostname, routing, or credential settings are incomplete or unsupported; review the applicable YACMan settings.");
            return null;
        }

        RdpGatewayUsage usage = bool.Parse(bypassText) ? RdpGatewayUsage.Detect : RdpGatewayUsage.Always;
        if (logonMethod == "1")
        {
            if (username is not null || domain is not null || password is { IsEmpty: false })
            {
                warnings.Add($"{location}: stored gateway username, domain and password were not imported for smart-card authentication.");
            }
            return new(usage, hostname, RdpGatewayCredentials.SmartCard);
        }
        if (bool.Parse(sharingText))
        {
            if (username is not null || domain is not null || password is { IsEmpty: false })
            {
                warnings.Add($"{location}: separate gateway username, domain and password were not imported because credential sharing is enabled.");
            }
            return new(usage, hostname);
        }

        SecretReference reference = new(Guid.NewGuid(), fileId);
        secrets.Add(new ProtectedSecret(reference, SecretKind.UsernamePassword, $"Imported gateway credentials - {location}",
            username: username, domain: domain));
        warnings.Add($"{location}: gateway password was not imported; it will be requested when connecting.");
        return new(usage, hostname, RdpGatewayCredentials.DirectPassword, directSecret: reference);
    }

    private static XElement? Setting(XElement parent, XElement properties, string name)
    {
        XElement? outer = Single(parent, name);
        XElement? inner = parent == properties ? null : Single(properties, name);
        if (outer is not null && inner is not null)
        {
            throw new InvalidDataException($"Duplicate '{name}' settings in '{parent.Name.LocalName}'.");
        }

        return outer ?? inner;
    }

    private void WarnNode(XElement element, string location, params string[] known)
    {
        WarnUnknown(element, location, [.. known, "logonCredentials", "connectionSettings", "gatewaySettings",
            "remoteDesktop", "localResources", "securitySettings", "displaySettings"]);
    }

    private bool Inherits(XElement element, string location)
    {
        string? inherit = (string?)element.Attribute("inherit");
        if (inherit is null || inherit.Equals("None", StringComparison.OrdinalIgnoreCase) ||
            inherit.Equals("Disabled", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (inherit.Equals("FromParent", StringComparison.OrdinalIgnoreCase))
        {
            if (element.Elements().Any())
            {
                warnings.Add($"{location}: values in inherited '{element.Name.LocalName}' were ignored.");
            }

            return true;
        }
        throw new InvalidDataException($"{location}: unsupported inheritance mode in '{element.Name.LocalName}'.");
    }

    private void WarnProperties(XElement properties, string location)
    {
        if (OptionalText(properties, "comment") is not null)
        {
            warnings.Add($"{location}: comments on files and groups are not supported.");
        }

        WarnUnknown(properties, location, "name", "expanded", "comment", "logonCredentials", "connectionSettings",
            "gatewaySettings", "remoteDesktop", "localResources", "securitySettings", "displaySettings");
    }

    private void WarnUnknown(XElement element, string location, params string[] known)
    {
        foreach (string name in element.Elements().Where(child => !known.Contains(child.Name.ToString(), StringComparer.Ordinal))
            .Select(child => child.Name.LocalName).Distinct(StringComparer.Ordinal))
        {
            warnings.Add($"{location}: '{name}' was not imported.");
        }
    }

    private static XElement? Single(XElement parent, string name, bool required = false)
    {
        XElement[] elements = [.. parent.Elements(name).Take(2)];
        if (elements.Length > 1 || (required && elements.Length == 0))
        {
            throw new InvalidDataException($"Expected exactly one '{name}' element in '{parent.Name.LocalName}'.");
        }

        return elements.SingleOrDefault();
    }

    private static string RequiredText(XElement parent, string name) => OptionalText(parent, name)
        ?? throw new InvalidDataException($"A non-empty '{name}' is required in '{parent.Name.LocalName}'.");

    private static string? OptionalText(XElement parent, string name)
    {
        string? value = Single(parent, name)?.Value.Trim();
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }
}
