using System.Security.Cryptography;
using System.Text;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;
using YACMan.Secrets.Dpapi;

namespace YACMan.App.Credentials;

internal sealed class CredentialSettingsEditor : TableLayoutPanel
{
    private enum CredentialMode { Inherit, None, Profile, Direct, Laps, GatewayToken }
    private sealed record Choice(string Text, CredentialMode Mode, ProfileReference? Reference = null)
    {
        public override string ToString() => Text;
    }
    private sealed record PasswordChoice(string Text, string? ProviderId, bool Available = true)
    {
        public override string ToString() => Text;
    }

    private readonly ComboBox credentialBox = new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox username = new(), domain = new(), password = new() { UseSystemPasswordChar = true };
    private readonly CheckBox replaceDirect = new() { Text = "Replace saved credential settings", AutoSize = true };
    private readonly ComboBox passwordModeBox = new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox lapsDomain = new();
    private readonly ComboBox lapsIdentity = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly Label lapsDomainLabel, lapsIdentityLabel;
    private readonly Label usernameLabel, domainLabel, passwordModeLabel, passwordLabel;
    private readonly Label credentialSource = new() { AutoSize = true };
    private readonly Label credentialSummary = new() { AutoSize = true };
    private readonly Label credentialExplanation = new() { AutoSize = true };
    private readonly Label featureNotice = new() { AutoSize = true };
    private readonly SettingsEditingContext context;
    private readonly ProfileSelection? original;
    private readonly SecretStore secrets;
    private readonly bool profileEditor;
    private readonly SecretKind? fixedKind;

    public CredentialSettingsEditor(SettingsEditingContext context, ProfileSelection? original, SecretStore secrets)
        : this(context, original, secrets, false)
    {
    }

    public CredentialSettingsEditor(SettingsEditingContext context, ProfileSelection? original, SecretStore secrets, bool profileEditor, SecretKind? fixedKind = null)
    {
        if (fixedKind is not (null or SecretKind.UsernamePassword or SecretKind.GatewayToken) || (fixedKind is not null && !profileEditor))
        {
            throw new ArgumentException("Fixed credentials must be a password or gateway token.", nameof(fixedKind));
        }
        this.context = context;
        this.original = original;
        this.secrets = secrets;
        this.profileEditor = profileEditor;
        this.fixedKind = fixedKind;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Dock = DockStyle.Top;
        ColumnCount = 2;
        ColumnStyles.Add(new(SizeType.AutoSize));
        ColumnStyles.Add(new(SizeType.Percent, 100));
        passwordModeBox.Items.Add(new PasswordChoice("Ask when needed (do not save)", null));
        foreach (string providerId in secrets.ProtectorIds)
        {
            passwordModeBox.Items.Add(new PasswordChoice(providerId == DpapiSecretProtector.ProviderId ? "Save with DPAPI" : $"Save with {providerId}", providerId));
        }

        passwordModeBox.SelectedIndex = 0;
        lapsIdentity.Items.AddRange(["Current Windows account", "Specified lookup account"]);
        lapsIdentity.SelectedIndex = 0;
        PopulateCredentials();
        Label credentialLabel = DialogLayout.AddRow(this, "Credentials:", credentialBox);
        credentialLabel.Visible = credentialBox.Visible = fixedKind is null;
        DialogLayout.AddRow(this, "", credentialSource);
        DialogLayout.AddRow(this, "", credentialSummary);
        DialogLayout.AddRow(this, "", replaceDirect);
        lapsDomainLabel = DialogLayout.AddRow(this, "LAPS domain (optional):", lapsDomain);
        lapsIdentityLabel = DialogLayout.AddRow(this, "LAPS lookup identity:", lapsIdentity);
        usernameLabel = DialogLayout.AddRow(this, "Username:", username);
        domainLabel = DialogLayout.AddRow(this, "Account domain:", domain);
        passwordLabel = DialogLayout.AddRow(this, "Password:", password);
        passwordModeLabel = DialogLayout.AddRow(this, "Password handling:", passwordModeBox);
        DialogLayout.AddRow(this, "", credentialExplanation);
        DialogLayout.AddRow(this, "", featureNotice);
        Control widthReference = fixedKind is null ? credentialBox : passwordModeBox;
        widthReference.SizeChanged += WidthReference_SizeChanged;
        credentialBox.SelectedIndexChanged += (_, _) => UpdateControls();
        lapsIdentity.SelectedIndexChanged += (_, _) => UpdateControls();
        replaceDirect.CheckedChanged += (_, _) => UpdateControls();
        passwordModeBox.SelectedIndexChanged += (_, _) => UpdateControls();
        WidthReference_SizeChanged(widthReference, EventArgs.Empty);
        UpdateControls();
    }

    private void WidthReference_SizeChanged(object? sender, EventArgs e)
    {
        if (sender is Control { Width: > 0 } reference)
        {
            Size maximumSize = new(reference.Width, 0);
            credentialSource.MaximumSize = maximumSize;
            credentialSummary.MaximumSize = maximumSize;
            credentialExplanation.MaximumSize = maximumSize;
        }
    }

    private void PopulateCredentials()
    {
        if (!profileEditor)
        {
            if (context.Level != SettingsEditingLevel.Global)
            {
                credentialBox.Items.Add(new Choice("Inherit", CredentialMode.Inherit));
            }
            credentialBox.Items.Add(new Choice("No credentials", CredentialMode.None));
        }
        if (fixedKind != SecretKind.GatewayToken)
        {
            credentialBox.Items.Add(new Choice("Username and password", CredentialMode.Direct));
        }
        if (profileEditor && fixedKind != SecretKind.UsernamePassword)
        {
            credentialBox.Items.Add(new Choice("RD Gateway access token", CredentialMode.GatewayToken));
        }
        bool lapsAvailable = ExternalCredentialSources.IsAvailable(ExternalCredentialSources.Laps);
        if (fixedKind is null && (lapsAvailable || original?.Laps is not null))
        {
            credentialBox.Items.Add(new Choice(lapsAvailable ? "LAPS" : "LAPS (provider unavailable)", CredentialMode.Laps));
        }
        if (!profileEditor)
        {
            IReadOnlyList<ProtectedSecret> snapshot = secrets.Snapshot();
            foreach (CredentialProfile profile in context.Workspace.GlobalProfiles)
            {
                if (CredentialProfileKindResolver.GetKind(profile, null, snapshot) is CredentialProfileKind.UsernamePassword or CredentialProfileKind.Laps)
                {
                    credentialBox.Items.Add(new Choice($"{profile.Name} (global, {profile.Id})", CredentialMode.Profile, new(profile.Id)));
                }
            }

            if (context.Level != SettingsEditingLevel.Global)
            {
                foreach (CredentialProfile profile in context.Workspace.Files.First(file => file.Id == context.FileId).Profiles)
                {
                    if (CredentialProfileKindResolver.GetKind(profile, context.FileId, snapshot) is CredentialProfileKind.UsernamePassword or CredentialProfileKind.Laps)
                    {
                        credentialBox.Items.Add(new Choice($"{profile.Name} (file, {profile.Id})", CredentialMode.Profile, new(profile.Id, context.FileId)));
                    }
                }
            }
        }
        Choice? selected = original is null ? credentialBox.Items.Cast<Choice>().First() : original.Laps is not null
            ? credentialBox.Items.Cast<Choice>().First(item => item.Mode == CredentialMode.Laps)
            : original.DirectSecret is not null ? credentialBox.Items.Cast<Choice>().First(item => item.Mode == OriginalDirectMode())
            : original.Reference is null ? credentialBox.Items.Cast<Choice>().First(item => item.Mode == (profileEditor ? CredentialMode.Direct : CredentialMode.None))
            : credentialBox.Items.Cast<Choice>().FirstOrDefault(item => item.Reference == original.Reference);
        if (selected is null)
        {
            ProfileReference missing = original?.Reference ?? throw new InvalidOperationException("Direct credentials are only supported on connections.");
            selected = new($"Unavailable or incompatible profile ({missing.ProfileId}, scope {missing.FileId?.ToString() ?? "global"})", CredentialMode.Profile, missing);
            credentialBox.Items.Add(selected);
        }
        credentialBox.SelectedItem = selected;
        ResolvedSetting<ProfileSelection>? inherited = context.InheritedCredentials;
        string inheritedValue = inherited?.Value.Reference is { } inheritedReference
            ? credentialBox.Items.Cast<Choice>().FirstOrDefault(item => item.Reference == inheritedReference)?.Text
                ?? $"Missing profile ({inheritedReference.ProfileId}, scope {inheritedReference.FileId?.ToString() ?? "global"})"
            : inherited?.Value.Laps is not null ? "LAPS" : inherited?.Value.DirectSecret is not null ? "Username and password" : "No credentials";
        credentialSource.Text = inherited is null ? "Inherited: no credentials configured" : $"Inherited: {inheritedValue}, source: {inherited.Source.Kind}";
        if (original?.Laps is { } laps)
        {
            lapsDomain.Text = laps.Domain ?? "";
            lapsIdentity.SelectedIndex = laps.UseCurrentAccount ? 0 : 1;
        }
        if (original?.DirectSecret is { } reference)
        {
            ProtectedSecret? existing = secrets.Snapshot().FirstOrDefault(secret => secret.Reference == reference);
            username.Text = existing?.Username;
            domain.Text = existing?.Domain;
            if (existing?.ProviderId is { } providerId)
            {
                PasswordChoice? saved = passwordModeBox.Items.Cast<PasswordChoice>().FirstOrDefault(choice => choice.ProviderId == providerId);
                if (saved is null)
                {
                    saved = new($"Unavailable protector: {providerId}", providerId, false);
                    passwordModeBox.Items.Add(saved);
                }
                passwordModeBox.SelectedItem = saved;
            }
            replaceDirect.Text = existing is null ? "Missing secret: replace credential settings"
                : fixedKind is { } expected && existing.Kind != expected ||
                  fixedKind is null && existing.Kind != SecretKind.UsernamePassword && !(profileEditor && existing.Kind == SecretKind.GatewayToken)
                    ? "Wrong secret type: replace credential settings"
                    : "Replace saved credential settings";
        }
    }

    private CredentialMode OriginalDirectMode() => fixedKind == SecretKind.GatewayToken ||
        (fixedKind is null && profileEditor && original?.DirectSecret is { } reference &&
         secrets.Snapshot().Any(secret => secret.Reference == reference && secret.Kind == SecretKind.GatewayToken))
            ? CredentialMode.GatewayToken : CredentialMode.Direct;

    private void UpdateControls()
    {
        CredentialMode mode = (credentialBox.SelectedItem as Choice)?.Mode ?? CredentialMode.Inherit;
        bool sameOriginal = mode == CredentialMode.Laps ? original?.Laps is not null
            : mode is CredentialMode.Direct or CredentialMode.GatewayToken && original?.DirectSecret is not null &&
                original.Laps is null && mode == OriginalDirectMode();
        replaceDirect.Visible = sameOriginal;
        bool edit = !sameOriginal || replaceDirect.Checked;
        bool laps = mode == CredentialMode.Laps;
        lapsDomainLabel.Visible = lapsDomain.Visible = laps;
        lapsIdentityLabel.Visible = lapsIdentity.Visible = laps;
        lapsDomain.Enabled = lapsIdentity.Enabled = laps && edit;
        featureNotice.Visible = laps && !ExternalCredentialSources.IsAvailable(ExternalCredentialSources.Laps);
        featureNotice.Text = "The LAPS provider is unavailable; connections using it will fail.";
        bool showAccount = mode == CredentialMode.Direct || (laps && lapsIdentity.SelectedIndex == 1);
        bool showSecret = showAccount || mode == CredentialMode.GatewayToken;
        usernameLabel.Visible = username.Visible = showAccount;
        domainLabel.Visible = domain.Visible = showAccount;
        passwordModeLabel.Visible = passwordModeBox.Visible = showSecret;
        passwordLabel.Visible = password.Visible = showSecret;
        passwordLabel.Text = mode == CredentialMode.GatewayToken ? "Access token:" : "Password:";
        passwordModeLabel.Text = mode == CredentialMode.GatewayToken ? "Token handling:" : "Password handling:";
        username.Enabled = domain.Enabled = edit && showAccount;
        passwordModeBox.Enabled = edit && showSecret;
        password.Enabled = edit && showSecret && passwordModeBox.SelectedItem is PasswordChoice { ProviderId: not null };
        if (fixedKind is null && !password.Enabled)
        {
            password.Clear();
        }

        credentialSource.Visible = mode == CredentialMode.Inherit && context.Level != SettingsEditingLevel.Global;
        bool showSummary = mode is CredentialMode.Inherit or CredentialMode.Profile;
        credentialSummary.Visible = showSummary;
        credentialExplanation.Visible = mode == CredentialMode.None || showSecret;
        if (mode == CredentialMode.None)
        {
            credentialExplanation.Text = NoCredentialsExplanation;
        }
        else if (showSecret && passwordModeBox.SelectedItem is PasswordChoice passwordChoice)
        {
            bool global = !edit && original?.DirectSecret is { } reference
                ? reference.FileId is null : context.Level == SettingsEditingLevel.Global;
            string description = DescribePasswordHandling(passwordChoice.ProviderId, passwordChoice.Available, global);
            credentialExplanation.Text = mode == CredentialMode.GatewayToken ? description.Replace("password", "access token") : description;
        }

        if (showSummary)
        {
            ProfileSelection? selection = mode == CredentialMode.Inherit ? context.InheritedCredentials?.Value
                : new ProfileSelection(((Choice)credentialBox.SelectedItem!).Reference);
            credentialSummary.Text = DescribeSelection(selection);
        }
    }

    private const string NoCredentialsExplanation = "YACMan will not provide credentials. When connecting over RDP, the RDP client may ask for credentials.";

    private string DescribeSelection(ProfileSelection? selection)
    {
        SecretReference? reference = selection?.DirectSecret;
        LapsSettings? laps = selection?.Laps;
        if (selection?.Reference is { } profileReference)
        {
            IReadOnlyList<CredentialProfile>? profiles = profileReference.FileId is null ? context.Workspace.GlobalProfiles
                : profileReference.FileId == context.FileId ? context.Workspace.Files.FirstOrDefault(file => file.Id == context.FileId)?.Profiles : null;
            CredentialProfile? profile = profiles?.FirstOrDefault(item => item.Id == profileReference.ProfileId);
            if (profile is null)
            {
                return $"Credential profile {profileReference.ProfileId} is missing or unavailable.";
            }
            reference = profile.Secret;
            laps = profile.Laps;
            if (reference is null && laps is null)
            {
                return "The selected credential profile has no secret configured.";
            }
        }

        string lapsDetails = laps is null ? "" : $"LAPS domain: {laps.Domain ?? "(this machine's domain)"}\nLAPS lookup identity: {(laps.UseCurrentAccount ? "Current Windows account" : "Specified lookup account")}\n";
        if (laps?.UseCurrentAccount == true)
        {
            return lapsDetails.TrimEnd();
        }
        if (reference is null)
        {
            return NoCredentialsExplanation;
        }

        ProtectedSecret? secret = secrets.Snapshot().FirstOrDefault(item => item.Reference == reference);
        if (secret is null)
        {
            return lapsDetails + "The selected credential secret is missing.";
        }
        if (secret.Kind != SecretKind.UsernamePassword || string.IsNullOrWhiteSpace(secret.Username))
        {
            return lapsDetails + "The selected secret is not a valid username and password credential.";
        }

        bool available = secret.ProviderId is null || secrets.ProtectorIds.Contains(secret.ProviderId);
        string handling = secret.ProviderId is null ? "Ask when needed (do not save)"
            : !available ? $"Unavailable protector: {secret.ProviderId}"
            : secret.ProviderId == DpapiSecretProtector.ProviderId ? "Save with DPAPI" : $"Save with {secret.ProviderId}";
        return $"{lapsDetails}Username: {secret.Username}\nAccount domain: {secret.Domain ?? "(not set)"}\nPassword handling: {handling}\n\n{DescribePasswordHandling(secret.ProviderId, available, reference.FileId is null)}";
    }

    private static string DescribePasswordHandling(string? providerId, bool available, bool global)
    {
        if (!available)
        {
            return $"The saved password protector '{providerId}' is unavailable. You will be asked for the password when needed.";
        }
        if (providerId is null)
        {
            return "The password is not saved. You will be asked for it on first use in each application session. It is encrypted with DPAPI and kept in memory for subsequent use.";
        }
        string destination = global ? "global settings" : "the connection file";
        return providerId == DpapiSecretProtector.ProviderId
            ? $"When saved, the password is encrypted with DPAPI for the current Windows user and stored in {destination}."
            : $"When saved, the password is encrypted by '{providerId}' and stored in {destination}.";
    }

    public (ProfileSelection? Selection, ProtectedSecret? NewSecret) Read(string secretName)
    {
        Choice choice = credentialBox.SelectedItem as Choice ?? throw new ArgumentException("Select credentials.");
        if (choice.Mode == CredentialMode.Inherit)
        {
            return (null, null);
        }

        if (choice.Mode == CredentialMode.None)
        {
            return (new(null), null);
        }

        if (choice.Mode == CredentialMode.Profile)
        {
            return (new(choice.Reference), null);
        }

        bool sameOriginal = choice.Mode == CredentialMode.Laps ? original?.Laps is not null
            : original?.DirectSecret is not null && original.Laps is null && choice.Mode == OriginalDirectMode();
        if (sameOriginal && !replaceDirect.Checked)
        {
            return (original, null);
        }

        LapsSettings? laps = choice.Mode == CredentialMode.Laps
            ? new(lapsDomain.Text.Trim(), lapsIdentity.SelectedIndex == 0) : null;
        if (laps?.UseCurrentAccount == true)
        {
            return (new(null, laps: laps), null);
        }

        bool gatewayToken = choice.Mode == CredentialMode.GatewayToken;
        if (!gatewayToken && string.IsNullOrWhiteSpace(username.Text))
        {
            throw new ArgumentException("Enter a username for the credential.");
        }

        SecretReference reference = new(Guid.NewGuid(), context.Level == SettingsEditingLevel.Global ? null : context.FileId);
        string? user = gatewayToken ? null : username.Text.Trim();
        string? domainValue = gatewayToken || string.IsNullOrWhiteSpace(domain.Text) ? null : domain.Text.Trim();
        SecretKind kind = gatewayToken ? SecretKind.GatewayToken : SecretKind.UsernamePassword;
        ProtectedSecret secret;
        if (passwordModeBox.SelectedItem is not PasswordChoice passwordChoice)
        {
            throw new ArgumentException("Select password handling.");
        }

        if (passwordChoice.ProviderId is { } providerId)
        {
            if (!passwordChoice.Available)
            {
                throw new ArgumentException("Select an available password protector.");
            }

            if (password.TextLength == 0)
            {
                throw new ArgumentException(gatewayToken ? "Enter an access token to save, or choose to ask when needed."
                    : "Enter a password to save, or choose to ask when needed.");
            }

            byte[] bytes = Encoding.UTF8.GetBytes(password.Text);
            try
            {
                using SecretValue value = new(bytes);
                secret = secrets.Protect(reference, kind, secretName, providerId, value, user, domainValue);
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        else
        {
            secret = new(reference, kind, secretName, username: user, domain: domainValue);
        }

        return (new(null, reference, laps), secret);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            password.Clear();
        }

        base.Dispose(disposing);
    }
}
