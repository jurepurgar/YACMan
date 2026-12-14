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
        if (context.Level == SettingsEditingLevel.File)
        {
            throw new ArgumentException("File-level RDP editing is not yet supported.", nameof(context));
        }

        ConnectionWorkspace workspace = context.Workspace;
        Guid fileId = context.FileId;
        Guid? parentId = context.ParentId;
        Dock = DockStyle.Fill;
        connection = new("Connection", workspace.ResolveSection(fileId, parentId, RdpConnectionSettings.Default), local.GetSection<RdpConnectionSettings>(), new ConnectionFields());
        gateway = new("Gateway", workspace.ResolveSection(fileId, parentId, RdpGatewaySettings.Default), local.GetSection<RdpGatewaySettings>(), new GatewayFields(workspace, fileId));
        resources = new("Local resources", workspace.ResolveSection<RdpLocalResourcesSettings>(fileId, parentId), local.GetSection<RdpLocalResourcesSettings>(), new ResourceFields());
        security = new("Security", workspace.ResolveSection<RdpSecuritySettings>(fileId, parentId), local.GetSection<RdpSecuritySettings>(), new SecurityFields());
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
        private readonly CheckBox useOverride = new() { Text = "Override this section", AutoSize = true, Dock = DockStyle.Top };
        private readonly Label source = new() { AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(0, 0, 0, 8) };
        private readonly Fields<T> fields;
        private readonly ResolvedSetting<T>? inherited;
        private readonly T? original;
        private T? draft;
        private bool updating;
        public TabPage Page { get; }

        public Section(string title, ResolvedSetting<T>? inherited, T? local, Fields<T> fields)
        {
            this.fields = fields;
            this.inherited = inherited;
            original = draft = local;
            Page = new TabPage(title) { Padding = new Padding(10), AutoScroll = true };
            fields.Panel.Dock = DockStyle.Top;
            Page.Controls.Add(fields.Panel);
            Page.Controls.Add(source);
            Page.Controls.Add(useOverride);
            useOverride.Checked = local is not null;
            ShowValues();
            useOverride.CheckedChanged += (_, _) =>
            {
                if (updating)
                {
                    return;
                }

                if (!useOverride.Checked)
                {
                    try { draft = fields.Read(); }
                    catch (ArgumentException ex)
                    {
                        if (MessageBox.Show(Page, $"The section contains invalid settings: {ex.Message}\n\nDiscard these edits?",
                            "Invalid settings", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                        {
                            updating = true;
                            useOverride.Checked = true;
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
            T? value = useOverride.Checked ? draft ?? inherited?.Value : inherited?.Value;
            source.Text = useOverride.Checked ? "Source: this item" : inherited is null ? "Source: no setting configured" : $"Source: {Describe(inherited.Source)}";
            fields.Panel.Visible = useOverride.Checked || value is not null;
            fields.Panel.Enabled = useOverride.Checked;
            fields.Write(value);
        }

        public T? GetValue()
        {
            if (!useOverride.Checked)
            {
                return null;
            }

            T value = fields.Read();
            if (Equals(value, original))
            {
                return original;
            }

            if (value is RdpLocalResourcesSettings a && original is RdpLocalResourcesSettings b &&
                a.SoundPlayback == b.SoundPlayback && a.RecordAudio == b.RecordAudio && a.KeyboardCombinations == b.KeyboardCombinations &&
                a.Clipboard == b.Clipboard && a.SmartCards == b.SmartCards && a.WebAuthn == b.WebAuthn && a.Ports == b.Ports &&
                a.Location == b.Location && a.Printers == b.Printers && a.Drives == b.Drives && a.SelectedDrives.SequenceEqual(b.SelectedDrives))
            {
                return original;
            }

            return value;
        }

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
        private RdpConnectionSettings initial = RdpConnectionSettings.Default;
        public ConnectionFields() { Row("Port:", port); Row("Start program:", program); Row("Working directory:", directory); Row("Load balancing:", loadBalance); }
        public override void Write(RdpConnectionSettings? value)
        {
            initial = value ?? RdpConnectionSettings.Default;
            port.Value = initial.Port; program.Text = initial.StartProgram; directory.Text = initial.WorkingDirectory; loadBalance.Text = initial.LoadBalanceInfo;
        }
        public override RdpConnectionSettings Read() => new((int)port.Value, Optional(program, initial.StartProgram), Optional(directory, initial.WorkingDirectory), Optional(loadBalance, initial.LoadBalanceInfo));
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
        public GatewayFields(ConnectionWorkspace workspace, Guid fileId)
        {
            foreach (CredentialProfile item in workspace.GlobalProfiles)
            {
                profile.Items.Add(new ProfileOption($"{item.Name} (global; {item.Id})", new(item.Id)));
            }

            foreach (CredentialProfile item in workspace.Files.First(file => file.Id == fileId).Profiles)
            {
                profile.Items.Add(new ProfileOption($"{item.Name} (file; {item.Id})", new(item.Id, fileId)));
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
            webAuthn.Text = "Unsupported; unchecked uses client default";
            webAuthn.AutoSize = true;
            Row("Sound playback:", sound); Row("Record audio:", record); Row("Windows keys:", keyboard); Row("Clipboard:", clipboard);
            Row("Smart cards:", cards); Row("WebAuthn:", webAuthn); Row("Ports:", ports); Row("Location:", location); Row("Printers:", printers);
            Row("Drives:", drives); Row("Selected drives (e.g. C:, D:):", selectedDrives);
        }
        public override void Write(RdpLocalResourcesSettings? value)
        {
            value ??= new(RdpSoundPlayback.Local, false, RdpKeyboardCombinations.FullScreenOnly, true, false, false, false, false, false, RdpDriveRedirection.None);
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
            value ??= new(RdpServerAuthentication.Warn, true, false, RdpCredentialProtection.None);
            authentication.SelectedItem = value.ServerAuthentication; credSsp.Checked = value.EnableCredSsp;
            webAccount.Checked = value.UseWebAccount; protection.SelectedItem = value.CredentialProtection;
        }
        public override RdpSecuritySettings Read() => new(Selected<RdpServerAuthentication>(authentication), credSsp.Checked, webAccount.Checked, Selected<RdpCredentialProtection>(protection));
    }
}
