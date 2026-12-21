using YACMan.App.Credentials;
using YACMan.Core.ConnectionSettings.Rdp;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;

namespace YACMan.App.Connections;

internal sealed class RdpSettingsEditor : TabControl
{
    private readonly Section<RdpConnectionSettings> connection;
    private readonly Section<RdpGatewaySettings> gateway;
    private readonly GatewayFields gatewayFields;
    private readonly Section<RdpLocalResourcesSettings> resources;
    private readonly Section<RdpSecuritySettings> security;

    public RdpSettingsEditor(SettingsEditingContext context, SettingsOverrides local, SecretStore secrets)
    {
        bool global = context.Level == SettingsEditingLevel.Global;
        Dock = DockStyle.Fill;
        connection = new("Connection", context, context.InheritedSection(RdpConnectionSettings.Default), local.GetSection<RdpConnectionSettings>(), new ConnectionFields(), global);
        ResolvedSetting<RdpGatewaySettings>? inheritedGateway = context.InheritedSection(RdpGatewaySettings.Default);
        gatewayFields = new(context, local.GetSection<RdpGatewaySettings>(), secrets);
        GatewayFields? inheritedGatewayFields = !global && inheritedGateway is not null ? new(context, inheritedGateway.Value, secrets) : null;
        gateway = new("Gateway", context, inheritedGateway, local.GetSection<RdpGatewaySettings>(), gatewayFields, global, inheritedGatewayFields);
        resources = new("Local resources", context, context.InheritedSection(RdpLocalResourcesSettings.Default), local.GetSection<RdpLocalResourcesSettings>(), new ResourceFields(), global);
        security = new("Security", context, context.InheritedSection(RdpSecuritySettings.Default), local.GetSection<RdpSecuritySettings>(), new SecurityFields(), global);
        TabPages.AddRange([connection.Page, gateway.Page, resources.Page, security.Page]);
    }

    public ProtectedSecret? NewSecret => gateway.IsInherited ? null : gatewayFields.NewSecret;

    public SettingsOverrides Apply(SettingsOverrides original, ProfileSelection? credentials)
    {
        List<SettingsSection> sections = [.. original.Sections.Where(section => section is not RdpConnectionSettings and not RdpGatewaySettings and not RdpLocalResourcesSettings and not RdpSecuritySettings)];
        Add(sections, connection.GetValue());
        Add(sections, resources.GetValue());
        Add(sections, security.GetValue());
        Add(sections, gateway.GetValue());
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
        private readonly Label source = new() { AutoSize = true };
        private readonly LinkLabel sourceLink = new() { Text = "Edit source", AutoSize = true, Visible = false };
        private readonly Fields<T> fields;
        private readonly Fields<T>? inheritedFields;
        private readonly ResolvedSetting<T>? inherited;
        private readonly SettingsEditingContext context;
        private readonly T? original;
        private readonly bool global;
        private T? draft;
        private bool updating;
        public TabPage Page { get; }
        public bool IsInherited => !global && inherit.Checked;

        public Section(string title, SettingsEditingContext context, ResolvedSetting<T>? inherited, T? local, Fields<T> fields, bool global, Fields<T>? inheritedFields = null)
        {
            this.context = context;
            this.fields = fields;
            this.inheritedFields = inheritedFields;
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
            if (inheritedFields is not null)
            {
                inheritedFields.Write(inherited?.Value);
                inheritedFields.Panel.Dock = DockStyle.Top;
                inheritedFields.Panel.Enabled = false;
                Page.Controls.Add(inheritedFields.Panel);
            }
            FlowLayoutPanel sourceRow = new() { AutoSize = true, Dock = DockStyle.Top, FlowDirection = FlowDirection.LeftToRight };
            sourceRow.Controls.Add(inherit);
            sourceRow.Controls.Add(source);
            sourceRow.Controls.Add(sourceLink);
            Page.Controls.Add(sourceRow);
            sourceLink.LinkClicked += (_, _) =>
            {
                if (inherited is not null)
                {
                    context.OpenSource(inherited.Source);
                }
            };
            inherit.Checked = local is null;
            if (fields.PreserveDraft)
            {
                fields.Write(local ?? fields.InitialDraft(inherited?.Value));
            }
            ShowValues();
            inherit.CheckedChanged += (_, _) =>
            {
                if (updating)
                {
                    return;
                }

                if (inherit.Checked && !fields.PreserveDraft)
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
            source.Text = inherit.Checked ? "" : "Source: this item";
            sourceLink.Text = inherited is null ? "Edit source" : context.SourceLinkText(inherited.Source);
            sourceLink.Visible = inherit.Checked && inherited is not null && inherited.Source.Kind != SettingsSourceKind.ProtocolDefault && context.NavigateSource is not null;
            fields.Panel.Visible = fields.PreserveDraft ? !inherit.Checked : !inherit.Checked || value is not null;
            fields.Panel.Enabled = !inherit.Checked;
            if (inheritedFields is not null)
            {
                inheritedFields.Panel.Visible = inherit.Checked;
            }
            if (!fields.PreserveDraft)
            {
                fields.Write(value);
            }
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
        public virtual bool PreserveDraft => false;
        public virtual T? InitialDraft(T? inherited) => inherited;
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

    private sealed record ProfileOption(string Text, ProfileReference Reference, CredentialProfileKind Kind)
    {
        public override string ToString() => Text;
    }

    private sealed record GatewayCredentialOption(string Text, RdpGatewayCredentials Value)
    {
        public override string ToString() => Text;
    }

    private sealed class GatewayFields : Fields<RdpGatewaySettings>
    {
        private readonly ComboBox usage = EnumBox<RdpGatewayUsage>();
        private readonly ComboBox credentials = new() { DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly TextBox hostname = new();
        private readonly ComboBox profile = new() { DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly List<ProfileOption> profiles = [];
        private readonly CredentialSettingsEditor passwordEditor, tokenEditor;
        private RdpGatewaySettings initial = RdpGatewaySettings.Default;
        public ProtectedSecret? NewSecret { get; private set; }
        public override bool PreserveDraft => true;

        public override RdpGatewaySettings? InitialDraft(RdpGatewaySettings? inherited) => inherited?.DirectSecret is not null
            ? new(inherited.Usage, inherited.Hostname) : inherited;

        public GatewayFields(SettingsEditingContext context, RdpGatewaySettings? local, SecretStore secrets)
        {
            ConnectionWorkspace workspace = context.Workspace;
            Guid? fileId = context.Level == SettingsEditingLevel.Global ? null : context.FileId;
            ProfileSelection? password = local is { Credentials: RdpGatewayCredentials.DirectPassword, DirectSecret: { } passwordReference } ? new(null, passwordReference) : null;
            ProfileSelection? token = local is { Credentials: RdpGatewayCredentials.DirectToken, DirectSecret: { } tokenReference } ? new(null, tokenReference) : null;
            passwordEditor = new(context, password, secrets, true, SecretKind.UsernamePassword);
            tokenEditor = new(context, token, secrets, true, SecretKind.GatewayToken);
            IReadOnlyList<ProtectedSecret> snapshot = secrets.Snapshot();
            usage.FormattingEnabled = true;
            usage.Format += (_, e) =>
            {
                if (e.ListItem is RdpGatewayUsage.Detect)
                {
                    e.Value = "Detect (use gateway if direct connection fails)";
                }
            };
            credentials.Items.AddRange([
                new GatewayCredentialOption("Same as remote computer", RdpGatewayCredentials.Connection),
                new GatewayCredentialOption("SmartCard", RdpGatewayCredentials.SmartCard),
                new GatewayCredentialOption("Username and password", RdpGatewayCredentials.DirectPassword),
                new GatewayCredentialOption("RD Gateway access token", RdpGatewayCredentials.DirectToken),
                new GatewayCredentialOption("Profile", RdpGatewayCredentials.Profile)
            ]);
            foreach (CredentialProfile item in workspace.GlobalProfiles)
            {
                profiles.Add(new ProfileOption($"{item.Name} (global; {item.Id})", new(item.Id), CredentialProfileKindResolver.GetKind(item, null, snapshot)));
            }

            if (fileId is { } id)
            {
                foreach (CredentialProfile item in workspace.Files.First(file => file.Id == id).Profiles)
                {
                    profiles.Add(new ProfileOption($"{item.Name} (file; {item.Id})", new(item.Id, id), CredentialProfileKindResolver.GetKind(item, id, snapshot)));
                }
            }

            Row("Usage:", usage); Row("Hostname:", hostname); Row("Credentials:", credentials); Row("Profile:", profile);
            Row("", passwordEditor); Row("", tokenEditor);
            usage.SelectedIndexChanged += (_, _) => UpdateControls();
            credentials.SelectedIndexChanged += (_, _) => UpdateControls();
        }

        private void UpdateControls()
        {
            bool enabled = usage.SelectedItem is RdpGatewayUsage selected && selected != RdpGatewayUsage.Never;
            hostname.Enabled = credentials.Enabled = enabled;
            profile.Enabled = enabled && credentials.SelectedItem is GatewayCredentialOption
                { Value: RdpGatewayCredentials.Profile or RdpGatewayCredentials.AccessToken };
            passwordEditor.Visible = credentials.SelectedItem is GatewayCredentialOption { Value: RdpGatewayCredentials.DirectPassword };
            tokenEditor.Visible = credentials.SelectedItem is GatewayCredentialOption { Value: RdpGatewayCredentials.DirectToken };
            passwordEditor.Enabled = tokenEditor.Enabled = enabled;
        }

        private void RefreshProfiles()
        {
            ProfileReference? selected = (profile.SelectedItem as ProfileOption)?.Reference;
            profile.Items.Clear();
            foreach (ProfileOption option in profiles.Where(item => item.Kind is CredentialProfileKind.UsernamePassword or CredentialProfileKind.GatewayToken))
            {
                profile.Items.Add(option);
            }
            profile.SelectedItem = profile.Items.Cast<ProfileOption>().FirstOrDefault(item => item.Reference == selected);
        }

        public override void Write(RdpGatewaySettings? value)
        {
            value ??= RdpGatewaySettings.Default;
            initial = value;
            usage.SelectedItem = value.Usage; hostname.Text = value.Hostname;
            RdpGatewayCredentials displayed = value.Credentials == RdpGatewayCredentials.AccessToken ? RdpGatewayCredentials.Profile : value.Credentials;
            GatewayCredentialOption? option = credentials.Items.Cast<GatewayCredentialOption>().FirstOrDefault(item => item.Value == displayed);
            credentials.SelectedItem = option ?? throw new InvalidOperationException("Unsupported gateway credential source.");
            RefreshProfiles();
            profile.SelectedItem = profile.Items.Cast<ProfileOption>().FirstOrDefault(item => item.Reference == value.Profile);
            if (value.Profile is { } missing && profile.SelectedItem is null)
            {
                ProfileOption missingOption = new($"Unavailable or incompatible profile ({missing.ProfileId}; scope {missing.FileId?.ToString() ?? "global"})", missing, CredentialProfileKind.Unavailable);
                profile.Items.Add(missingOption); profile.SelectedItem = missingOption;
            }
            UpdateControls();
        }
        public override RdpGatewaySettings Read()
        {
            NewSecret = null;
            RdpGatewayUsage selectedUsage = Selected<RdpGatewayUsage>(usage);
            if (selectedUsage == RdpGatewayUsage.Never)
            {
                return new(selectedUsage, Optional(hostname, initial.Hostname), initial.Credentials, initial.Profile, initial.DirectSecret);
            }
            RdpGatewayCredentials selected = credentials.SelectedItem is GatewayCredentialOption option
                ? option.Value : throw new ArgumentException("A gateway credential source has no selected value.");
            ProfileOption? selectedProfile = selected == RdpGatewayCredentials.Profile ? profile.SelectedItem as ProfileOption : null;
            ProfileReference? reference = selectedProfile?.Reference;
            if (selectedProfile?.Kind == CredentialProfileKind.GatewayToken ||
                (selectedProfile?.Kind == CredentialProfileKind.Unavailable && reference == initial.Profile && initial.Credentials == RdpGatewayCredentials.AccessToken))
            {
                selected = RdpGatewayCredentials.AccessToken;
            }
            if (selected is RdpGatewayCredentials.Profile or RdpGatewayCredentials.AccessToken && reference is null)
            {
                if (selectedUsage != RdpGatewayUsage.Never)
                {
                    throw new ArgumentException("Select a gateway credential profile.");
                }
                selected = initial.Credentials;
                reference = initial.Profile;
            }
            SecretReference? directSecret = null;
            if (selected is RdpGatewayCredentials.DirectPassword or RdpGatewayCredentials.DirectToken)
            {
                CredentialSettingsEditor editor = selected == RdpGatewayCredentials.DirectToken ? tokenEditor : passwordEditor;
                (ProfileSelection? selection, ProtectedSecret? secret) = editor.Read("RD Gateway credentials");
                directSecret = selection?.DirectSecret ?? throw new ArgumentException("Configure direct gateway credentials.");
                NewSecret = secret;
            }
            return new(selectedUsage, Optional(hostname, initial.Hostname), selected, reference, directSecret);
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
