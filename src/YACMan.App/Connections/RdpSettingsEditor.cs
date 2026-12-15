using YACMan.Core.ConnectionSettings.Rdp;
using YACMan.Core.ConnectionTree;

namespace YACMan.App.Connections;

internal sealed class RdpSettingsEditor : TabControl
{
    private readonly Section<RdpConnectionSettings> connection;
    private readonly Section<RdpGatewaySettings> gateway;
    private readonly Section<RdpLocalResourcesSettings> resources;
    private readonly Section<RdpSecuritySettings> security;

    public RdpSettingsEditor(SettingsEditingContext context, SettingsOverrides local)
    {
        ConnectionWorkspace workspace = context.Workspace;
        Guid? fileId = context.Level == SettingsEditingLevel.Global ? null : context.FileId;
        bool global = context.Level == SettingsEditingLevel.Global;
        Dock = DockStyle.Fill;
        connection = new("Connection", context.InheritedSection(RdpConnectionSettings.Default), local.GetSection<RdpConnectionSettings>(), new ConnectionFields(), global);
        gateway = new("Gateway", context.InheritedSection(RdpGatewaySettings.Default), local.GetSection<RdpGatewaySettings>(), new GatewayFields(workspace, fileId), global);
        resources = new("Local resources", context.InheritedSection(RdpLocalResourcesSettings.Default), local.GetSection<RdpLocalResourcesSettings>(), new ResourceFields(), global);
        security = new("Security", context.InheritedSection(RdpSecuritySettings.Default), local.GetSection<RdpSecuritySettings>(), new SecurityFields(), global);
        TabPages.AddRange([connection.Page, gateway.Page, resources.Page, security.Page]);
    }

    public SettingsOverrides Apply(SettingsOverrides original, ProfileSelection? credentials)
    {
        List<SettingsSection> sections = [.. original.Sections.Where(section => section is not RdpConnectionSettings and not RdpGatewaySettings and not RdpLocalResourcesSettings and not RdpSecuritySettings)];
        Add(sections, connection.GetValue());
        Add(sections, gateway.GetValue());
        Add(sections, resources.GetValue());
        Add(sections, security.GetValue());
        if (Equals(credentials, original.Credentials) && sections.Count == original.Sections.Count &&
            sections.All(section => original.Sections.Contains(section)))
        {
            return original;
        }

        return new(sections, credentials);
    }

    private static void Add<T>(List<SettingsSection> sections, T? value) where T : SettingsSection
    {
        if (value is not null)
        {
            sections.Add(value);
        }
    }

    private sealed class Section<T> where T : SettingsSection
    {
        private readonly CheckBox inherit = new() { Text = "Inherit from parent", AutoSize = true, Dock = DockStyle.Top };
        private readonly Label source = new() { AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(0, 0, 0, 8) };
        private readonly Fields<T> fields;
        private readonly ResolvedSetting<T>? inherited;
        private readonly T? original;
        private readonly bool global;
        private T? draft;
        private bool updating;
        public TabPage Page { get; }

        public Section(string title, ResolvedSetting<T>? inherited, T? local, Fields<T> fields, bool global)
        {
            this.fields = fields;
            this.inherited = inherited;
            this.global = global;
            original = draft = local;
            Page = new TabPage(title) { Padding = new Padding(10), AutoScroll = true };
            fields.Panel.Dock = DockStyle.Top;
            Page.Controls.Add(fields.Panel);
            if (global)
            {
                fields.Write(local ?? inherited?.Value);
                return;
            }
            Page.Controls.Add(source);
            Page.Controls.Add(inherit);
            inherit.Checked = local is null;
            ShowValues();
            inherit.CheckedChanged += (_, _) =>
            {
                if (updating)
                {
                    return;
                }

                if (inherit.Checked)
                {
                    try { draft = fields.Read(); }
                    catch (ArgumentException ex)
                    {
                        if (MessageBox.Show(Page, $"The section contains invalid settings: {ex.Message}\n\nDiscard these edits?",
                            "Invalid settings", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                        {
                            updating = true;
                            inherit.Checked = false;
                            updating = false;
                            return;
                        }
                        draft = null;
                    }
                }
                ShowValues();
            };
        }

        private void ShowValues()
        {
            T? value = inherit.Checked ? inherited?.Value : draft ?? inherited?.Value;
            source.Text = inherit.Checked ? inherited is null ? "Source: no setting configured" : $"Source: {Describe(inherited.Source)}" : "Source: this item";
            fields.Panel.Visible = !inherit.Checked || value is not null;
            fields.Panel.Enabled = !inherit.Checked;
            fields.Write(value);
        }

        public T? GetValue()
        {
            if (!global && inherit.Checked)
            {
                return null;
            }

            T value = fields.Read();
            return SameValues(value, original) ? original : value;
        }

        private static bool SameValues(T value, T? other) => Equals(value, other) ||
            (value is RdpLocalResourcesSettings a && other is RdpLocalResourcesSettings b &&
                a.SoundPlayback == b.SoundPlayback && a.RecordAudio == b.RecordAudio && a.KeyboardCombinations == b.KeyboardCombinations &&
                a.Clipboard == b.Clipboard && a.SmartCards == b.SmartCards && a.WebAuthn == b.WebAuthn && a.Ports == b.Ports &&
                a.Location == b.Location && a.Printers == b.Printers && a.Drives == b.Drives && a.SelectedDrives.SequenceEqual(b.SelectedDrives));

        private static string Describe(SettingsSource source) => source.Kind switch
        {
            SettingsSourceKind.ProtocolDefault => "protocol default",
            SettingsSourceKind.Global => "global defaults",
            SettingsSourceKind.File => "connection file",
            SettingsSourceKind.Node => $"parent group ({source.NodeId})",
            _ => throw new ArgumentOutOfRangeException(nameof(source))
        };
    }

    private abstract class Fields<T> where T : SettingsSection
    {
        public TableLayoutPanel Panel { get; } = new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2 };
        protected Fields()
        {
            Panel.ColumnStyles.Add(new(SizeType.AutoSize));
            Panel.ColumnStyles.Add(new(SizeType.Percent, 100));
        }
        protected void Row(string title, Control control)
        {
            int row = Panel.RowCount++;
            Panel.RowStyles.Add(new(SizeType.AutoSize));
            Panel.Controls.Add(new Label { Text = title, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
            control.Dock = DockStyle.Fill;
            Panel.Controls.Add(control, 1, row);
        }
        protected static ComboBox EnumBox<TEnum>() where TEnum : struct, Enum
        {
            ComboBox box = new() { DropDownStyle = ComboBoxStyle.DropDownList };
            box.Items.AddRange([.. Enum.GetValues<TEnum>().Cast<object>()]);
            return box;
        }
        protected static TEnum Selected<TEnum>(ComboBox box) where TEnum : struct, Enum =>
            box.SelectedItem is TEnum value ? value : throw new ArgumentException("A setting has no selected value.");
        protected static string? Optional(TextBox box, string? initial) =>
            box.TextLength == 0 ? initial == string.Empty ? string.Empty : null : box.Text;
        public abstract void Write(T? value);
        public abstract T Read();
    }

    private sealed class ConnectionFields : Fields<RdpConnectionSettings>
    {
        private readonly NumericUpDown port = new() { Minimum = 1, Maximum = 65535 };
        private readonly TextBox program = new(), directory = new(), loadBalance = new();
        private readonly CheckBox administerServer = new() { Text = "Connect to admin session", AutoSize = true };
        private RdpConnectionSettings initial = RdpConnectionSettings.Default;
        public ConnectionFields() { Row("Port:", port); Row("Start program:", program); Row("Working directory:", directory); Row("Load balancing:", loadBalance); Row("Session:", administerServer); }
        public override void Write(RdpConnectionSettings? value)
        {
            initial = value ?? RdpConnectionSettings.Default;
            port.Value = initial.Port; program.Text = initial.StartProgram; directory.Text = initial.WorkingDirectory; loadBalance.Text = initial.LoadBalanceInfo;
            administerServer.Checked = initial.ConnectToAdministerServer;
        }
        public override RdpConnectionSettings Read() => new((int)port.Value, Optional(program, initial.StartProgram), Optional(directory, initial.WorkingDirectory), Optional(loadBalance, initial.LoadBalanceInfo), administerServer.Checked);
    }

    private sealed record ProfileOption(string Text, ProfileReference Reference)
    {
        public override string ToString() => Text;
    }

    private sealed class GatewayFields : Fields<RdpGatewaySettings>
    {
        private readonly ComboBox usage = EnumBox<RdpGatewayUsage>(), credentials = EnumBox<RdpGatewayCredentials>();
        private readonly TextBox hostname = new();
        private readonly ComboBox profile = new() { DropDownStyle = ComboBoxStyle.DropDownList };
        private string? initialHostname;
        public GatewayFields(ConnectionWorkspace workspace, Guid? fileId)
        {
            foreach (CredentialProfile item in workspace.GlobalProfiles)
            {
                profile.Items.Add(new ProfileOption($"{item.Name} (global; {item.Id})", new(item.Id)));
            }

            if (fileId is { } id)
            {
                foreach (CredentialProfile item in workspace.Files.First(file => file.Id == id).Profiles)
                {
                    profile.Items.Add(new ProfileOption($"{item.Name} (file; {item.Id})", new(item.Id, id)));
                }
            }

            Row("Usage:", usage); Row("Hostname:", hostname); Row("Credentials:", credentials); Row("Profile:", profile);
        }
        public override void Write(RdpGatewaySettings? value)
        {
            value ??= RdpGatewaySettings.Default;
            initialHostname = value.Hostname;
            usage.SelectedItem = value.Usage; hostname.Text = value.Hostname; credentials.SelectedItem = value.Credentials;
            profile.SelectedItem = profile.Items.Cast<ProfileOption>().FirstOrDefault(option => option.Reference == value.Profile);
            if (value.Profile is { } missing && profile.SelectedItem is null)
            {
                ProfileOption option = new($"Missing profile ({missing.ProfileId}; scope {missing.FileId?.ToString() ?? "global"})", missing);
                profile.Items.Add(option); profile.SelectedItem = option;
            }
        }
        public override RdpGatewaySettings Read()
        {
            RdpGatewayCredentials selected = Selected<RdpGatewayCredentials>(credentials);
            ProfileReference? reference = selected == RdpGatewayCredentials.Profile
                ? (profile.SelectedItem as ProfileOption)?.Reference ?? throw new ArgumentException("Select a gateway credential profile.") : null;
            return new(Selected<RdpGatewayUsage>(usage), Optional(hostname, initialHostname), selected, reference);
        }
    }

    private sealed class ResourceFields : Fields<RdpLocalResourcesSettings>
    {
        private readonly ComboBox sound = EnumBox<RdpSoundPlayback>(), keyboard = EnumBox<RdpKeyboardCombinations>(), drives = EnumBox<RdpDriveRedirection>();
        private readonly CheckBox record = new(), clipboard = new(), cards = new(), webAuthn = new(), ports = new(), location = new(), printers = new();
        private readonly TextBox selectedDrives = new();
        private IReadOnlyList<string> initialDrives = [];
        public ResourceFields()
        {
            webAuthn.Text = "Unchecked uses client default";
            webAuthn.AutoSize = true;
            Row("Sound playback:", sound); Row("Record audio:", record); Row("Windows keys:", keyboard); Row("Clipboard:", clipboard);
            Row("Smart cards:", cards); Row("WebAuthn:", webAuthn); Row("Ports:", ports); Row("Location:", location); Row("Printers:", printers);
            Row("Drives:", drives); Row("Selected drives (e.g. C:, D:):", selectedDrives);
        }
        public override void Write(RdpLocalResourcesSettings? value)
        {
            value ??= RdpLocalResourcesSettings.Default;
            sound.SelectedItem = value.SoundPlayback; record.Checked = value.RecordAudio; keyboard.SelectedItem = value.KeyboardCombinations;
            clipboard.Checked = value.Clipboard; cards.Checked = value.SmartCards; webAuthn.Checked = value.WebAuthn; ports.Checked = value.Ports;
            location.Checked = value.Location; printers.Checked = value.Printers; drives.SelectedItem = value.Drives;
            initialDrives = value.SelectedDrives;
            selectedDrives.Text = string.Join(", ", initialDrives);
        }
        public override RdpLocalResourcesSettings Read()
        {
            RdpDriveRedirection selected = Selected<RdpDriveRedirection>(drives);
            string[] items = selectedDrives.Text == string.Join(", ", initialDrives) ? [.. initialDrives]
                : string.IsNullOrWhiteSpace(selectedDrives.Text) ? [] : selectedDrives.Text.Split(',', StringSplitOptions.TrimEntries);
            if (selected != RdpDriveRedirection.Selected && items.Length != 0)
            {
                throw new ArgumentException("Clear selected drives or choose Selected drive redirection.");
            }
            if (selected == RdpDriveRedirection.Selected && items.Length == 0)
            {
                throw new ArgumentException("Specify at least one drive for selected drive redirection.");
            }

            return new(Selected<RdpSoundPlayback>(sound), record.Checked, Selected<RdpKeyboardCombinations>(keyboard), clipboard.Checked,
                cards.Checked, webAuthn.Checked, ports.Checked, location.Checked, printers.Checked, selected, items);
        }
    }

    private sealed class SecurityFields : Fields<RdpSecuritySettings>
    {
        private readonly ComboBox authentication = EnumBox<RdpServerAuthentication>(), protection = EnumBox<RdpCredentialProtection>();
        private readonly CheckBox credSsp = new(), webAccount = new();
        public SecurityFields() { Row("Server authentication:", authentication); Row("Enable CredSSP:", credSsp); Row("Use web account:", webAccount); Row("Credential protection:", protection); }
        public override void Write(RdpSecuritySettings? value)
        {
            value ??= RdpSecuritySettings.Default;
            authentication.SelectedItem = value.ServerAuthentication; credSsp.Checked = value.EnableCredSsp;
            webAccount.Checked = value.UseWebAccount; protection.SelectedItem = value.CredentialProtection;
        }
        public override RdpSecuritySettings Read() => new(Selected<RdpServerAuthentication>(authentication), credSsp.Checked, webAccount.Checked, Selected<RdpCredentialProtection>(protection));
    }
}
