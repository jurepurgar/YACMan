using System.Security.Cryptography;
using System.Text;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;
using YACMan.Secrets.Dpapi;

namespace YACMan.App.Credentials;

internal sealed class CredentialSettingsEditor : TableLayoutPanel
{
    private enum CredentialMode { Inherit, None, Profile, Direct, Laps, GatewayToken, SshKeyFile }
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
    private readonly TextBox privateKeyPath = new() { Dock = DockStyle.Fill };
    private readonly Button browseKey = new() { Text = "...", AutoSize = false, Width = 32, Height = 23, Dock = DockStyle.Right };
    private readonly CheckBox hasPassphrase = new() { Text = "Private key has a passphrase", AutoSize = true };
    private readonly CheckBox replaceDirect = new() { Text = "Replace saved credential settings", AutoSize = true };
    private readonly ComboBox passwordModeBox = new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox lapsDomain = new();
    private readonly ComboBox lapsIdentity = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly Label lapsDomainLabel, lapsIdentityLabel;
    private readonly Label usernameLabel, domainLabel, passwordModeLabel, passwordLabel, privateKeyLabel;
    private readonly TableLayoutPanel privateKeyControls = new() { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 2 };
    private CredentialMode previousMode;
    private bool refreshingProfile;
    private readonly Label credentialSource = new() { AutoSize = true };
    private readonly LinkLabel credentialSourceLink = new() { Text = "Edit source", AutoSize = true, Visible = false };
    private readonly FlowLayoutPanel credentialSourcePanel = new() { AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
    private readonly Label credentialSummary = new() { AutoSize = true };
    private readonly LinkLabel editProfile = new() { Text = "Edit profile", AutoSize = true, Visible = false };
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
        Label credentialLabel =        DialogLayout.AddRow(this, "Credentials:", credentialBox);
        credentialLabel.Visible = credentialBox.Visible = fixedKind is null;
        credentialSourcePanel.Controls.Add(credentialSource);
        credentialSourcePanel.Controls.Add(credentialSourceLink);
        credentialSourceLink.LinkClicked += (_, _) =>
        {
            if (context.InheritedCredentials is { } inherited)
            {
                context.OpenSource(inherited.Source);
            }
        };
        DialogLayout.AddRow(this, "", credentialSourcePanel);
        DialogLayout.AddRow(this, "", editProfile);
        DialogLayout.AddRow(this, "", credentialSummary);
        DialogLayout.AddRow(this, "", replaceDirect);
        editProfile.LinkClicked += (_, _) =>
        {
            if (SelectedProfileReference() is { } reference && FindForm() is { } owner)
            {
                context.Service?.EditProfile(owner, reference);
            }
        };
        if (context.Service is { } service)
        {
            service.ProfileChanged += RefreshProfile;
        }
        lapsDomainLabel = DialogLayout.AddRow(this, "LAPS domain (optional):", lapsDomain);
        lapsIdentityLabel = DialogLayout.AddRow(this, "LAPS lookup identity:", lapsIdentity);
        usernameLabel = DialogLayout.AddRow(this, "Username:", username);
        domainLabel = DialogLayout.AddRow(this, "Domain:", domain);
        privateKeyControls.ColumnStyles.Add(new(SizeType.Percent, 100));
        privateKeyControls.ColumnStyles.Add(new(SizeType.Absolute, 32));
        privateKeyControls.Controls.Add(privateKeyPath, 0, 0);
        privateKeyControls.Controls.Add(browseKey, 1, 0);
        privateKeyLabel = DialogLayout.AddRow(this, "Private key file:", privateKeyControls);
        DialogLayout.AddRow(this, "", hasPassphrase);
        passwordLabel = DialogLayout.AddRow(this, "Password:", password);
        passwordModeLabel = DialogLayout.AddRow(this, "Password handling:", passwordModeBox);
        DialogLayout.AddRow(this, "", credentialExplanation);
        DialogLayout.AddRow(this, "", featureNotice);
        Control widthReference = fixedKind is null ? credentialBox : passwordModeBox;
        widthReference.SizeChanged += WidthReference_SizeChanged;
        previousMode = ((Choice)credentialBox.SelectedItem!).Mode;
        credentialBox.SelectedIndexChanged += (_, _) =>
        {
            if (refreshingProfile || credentialBox.SelectedItem is not Choice selected)
            {
                return;
            }
            CredentialMode currentMode = selected.Mode;
            if ((previousMode == CredentialMode.SshKeyFile) != (currentMode == CredentialMode.SshKeyFile))
            {
                password.Clear();
            }
            previousMode = currentMode;
            UpdateControls();
        };
        lapsIdentity.SelectedIndexChanged += (_, _) => UpdateControls();
        replaceDirect.CheckedChanged += (_, _) => UpdateControls();
        passwordModeBox.SelectedIndexChanged += (_, _) => UpdateControls();
        hasPassphrase.CheckedChanged += (_, _) => UpdateControls();
        browseKey.Click += BrowseKey_Click;
        WidthReference_SizeChanged(widthReference, EventArgs.Empty);
        UpdateControls();
    }

    private void BrowseKey_Click(object? sender, EventArgs e)
    {
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string sshDirectory = Path.Combine(userProfile, ".ssh");
        using OpenFileDialog dialog = new()
        {
            Title = "Select SSH private key",
            Filter = "All files (*.*)|*.*",
            CheckFileExists = true,
            InitialDirectory = Directory.Exists(sshDirectory) ? sshDirectory : userProfile
        };
        if (dialog.ShowDialog(FindForm()) == DialogResult.OK)
        {
            privateKeyPath.Text = dialog.FileName;
        }
    }

    private static string DescribeSource(SettingsSource source) => source.Kind switch
    {
        SettingsSourceKind.Global => "global defaults",
        SettingsSourceKind.File => "connection file",
        SettingsSourceKind.Node => "parent item",
        SettingsSourceKind.ProtocolDefault => "built-in default",
        _ => source.Kind.ToString()
    };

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
        if (fixedKind is null)
        {
            credentialBox.Items.Add(new Choice("SSH private key file", CredentialMode.SshKeyFile));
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
                if (CredentialProfileKindResolver.GetKind(profile, null, snapshot) is CredentialProfileKind.UsernamePassword or CredentialProfileKind.Laps or CredentialProfileKind.SshKeyFile)
                {
                    credentialBox.Items.Add(new Choice($"{profile.Name} · Global", CredentialMode.Profile, new(profile.Id)));
                }
            }

            if (context.Level != SettingsEditingLevel.Global)
            {
                foreach (CredentialProfile profile in context.Workspace.Files.First(file => file.Id == context.FileId).Profiles)
                {
                    if (CredentialProfileKindResolver.GetKind(profile, context.FileId, snapshot) is CredentialProfileKind.UsernamePassword or CredentialProfileKind.Laps or CredentialProfileKind.SshKeyFile)
                    {
                        ConnectionDocument? file = context.Workspace.Files.FirstOrDefault(item => item.Id == context.FileId);
                        credentialBox.Items.Add(new Choice($"{profile.Name} · Connection file: {file?.Name ?? "file"}", CredentialMode.Profile, new(profile.Id, context.FileId)));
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
            selected = new($"Unavailable profile · {(missing.FileId is null ? "Global" : "Connection file")}", CredentialMode.Profile, missing);
            credentialBox.Items.Add(selected);
        }
        credentialBox.SelectedItem = selected;
        ResolvedSetting<ProfileSelection>? inherited = context.InheritedCredentials;
        string inheritedValue = inherited?.Value.Reference is { } inheritedReference
            ? credentialBox.Items.Cast<Choice>().FirstOrDefault(item => item.Reference == inheritedReference)?.Text
                ?? $"Unavailable profile · {(inheritedReference.FileId is null ? "Global" : "Connection file")}"
            : inherited?.Value.Laps is not null ? "LAPS"
            : inherited?.Value.DirectSecret is { } inheritedSecret
                ? secrets.Snapshot().FirstOrDefault(secret => secret.Reference == inheritedSecret)?.Kind == SecretKind.SshKeyFile
                    ? "SSH private key file" : "Username and password"
                : "No credentials";
        credentialSource.Text = inherited is null ? "No inherited credentials" : inheritedValue;
        credentialSourceLink.Visible = false;
        credentialSourceLink.Text = inherited is null
            ? "Edit source"
            : context.SourceLinkText(inherited.Source);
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
            privateKeyPath.Text = existing?.PrivateKeyPath;
            hasPassphrase.Checked = existing?.HasPassphrase == true;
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
                  fixedKind is null && existing.Kind is not (SecretKind.UsernamePassword or SecretKind.SshKeyFile) && !(profileEditor && existing.Kind == SecretKind.GatewayToken)
                    ? "Wrong secret type: replace credential settings"
                    : "Replace saved credential settings";
        }
    }

    private CredentialMode OriginalDirectMode()
    {
        if (fixedKind == SecretKind.GatewayToken)
        {
            return CredentialMode.GatewayToken;
        }
        SecretKind? kind = original?.DirectSecret is { } reference
            ? secrets.Snapshot().FirstOrDefault(secret => secret.Reference == reference)?.Kind : null;
        return fixedKind is null && kind == SecretKind.SshKeyFile ? CredentialMode.SshKeyFile
            : fixedKind is null && profileEditor && kind == SecretKind.GatewayToken ? CredentialMode.GatewayToken
            : CredentialMode.Direct;
    }

    private void UpdateControls()
    {
        CredentialMode mode = (credentialBox.SelectedItem as Choice)?.Mode ?? CredentialMode.Inherit;
        bool sameOriginal = mode == CredentialMode.Laps ? original?.Laps is not null
            : mode is CredentialMode.Direct or CredentialMode.GatewayToken or CredentialMode.SshKeyFile && original?.DirectSecret is not null &&
                original.Laps is null && mode == OriginalDirectMode();
        replaceDirect.Visible = sameOriginal;
        bool edit = !sameOriginal || replaceDirect.Checked;
        bool laps = mode == CredentialMode.Laps;
        lapsDomainLabel.Visible = lapsDomain.Visible = laps;
        lapsIdentityLabel.Visible = lapsIdentity.Visible = laps;
        lapsDomain.Enabled = lapsIdentity.Enabled = laps && edit;
        featureNotice.Visible = laps && !ExternalCredentialSources.IsAvailable(ExternalCredentialSources.Laps);
        featureNotice.Text = "The LAPS provider is unavailable; connections using it will fail.";
        bool key = mode == CredentialMode.SshKeyFile;
        bool showAccount = mode == CredentialMode.Direct || key || (laps && lapsIdentity.SelectedIndex == 1);
        bool showSecret = mode == CredentialMode.Direct || (laps && lapsIdentity.SelectedIndex == 1) || mode == CredentialMode.GatewayToken || (key && hasPassphrase.Checked);
        usernameLabel.Visible = username.Visible = showAccount;
        domainLabel.Visible = domain.Visible = showAccount;
        privateKeyLabel.Visible = privateKeyControls.Visible = hasPassphrase.Visible = key;
        privateKeyControls.Enabled = hasPassphrase.Enabled = key && edit;
        passwordModeLabel.Visible = passwordModeBox.Visible = showSecret;
        passwordLabel.Visible = password.Visible = showSecret;
        passwordLabel.Text = mode == CredentialMode.GatewayToken ? "Access token:" : key ? "Passphrase:" : "Password:";
        passwordModeLabel.Text = mode == CredentialMode.GatewayToken ? "Token handling:" : key ? "Passphrase handling:" : "Password handling:";
        username.Enabled = domain.Enabled = edit && showAccount;
        passwordModeBox.Enabled = edit && showSecret;
        password.Enabled = edit && showSecret && passwordModeBox.SelectedItem is PasswordChoice { ProviderId: not null };
        if (fixedKind is null && !password.Enabled)
        {
            password.Clear();
        }

        bool isInheritanceSelected = mode == CredentialMode.Inherit && context.Level != SettingsEditingLevel.Global;
        credentialSourcePanel.Visible = isInheritanceSelected;
        credentialSource.Visible = isInheritanceSelected;
        ResolvedSetting<ProfileSelection>? inheritedCredentials = context.InheritedCredentials;
        credentialSourceLink.Text = inheritedCredentials is null
            ? "Edit source"
            : context.SourceLinkText(inheritedCredentials.Source);
        credentialSourceLink.Visible = isInheritanceSelected && inheritedCredentials is not null &&
            inheritedCredentials.Source.Kind != SettingsSourceKind.ProtocolDefault && context.Service is not null;
        bool showSummary = mode is CredentialMode.Inherit or CredentialMode.Profile;
        ProfileReference? selectedProfile = SelectedProfileReference();
        editProfile.Visible = !profileEditor && context.Service is not null && selectedProfile is not null && FindProfile(selectedProfile) is not null;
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
            credentialExplanation.Text = mode == CredentialMode.GatewayToken ? description.Replace("password", "access token")
                : key ? description.Replace("password", "passphrase") : description;
        }

        if (showSummary)
        {
            ProfileSelection? selection = mode == CredentialMode.Inherit ? context.InheritedCredentials?.Value
                : new ProfileSelection(((Choice)credentialBox.SelectedItem!).Reference);
            credentialSummary.Text = DescribeSelection(selection);
        }
    }

    private ProfileReference? SelectedProfileReference()
    {
        return credentialBox.SelectedItem is Choice choice ? choice.Mode switch
        {
            CredentialMode.Profile => choice.Reference,
            CredentialMode.Inherit => context.InheritedCredentials?.Value.Reference,
            _ => null
        } : null;
    }

    private CredentialProfile? FindProfile(ProfileReference reference)
    {
        if (reference.FileId is null)
        {
            return context.CurrentWorkspace.GlobalProfiles.FirstOrDefault(profile => profile.Id == reference.ProfileId);
        }
        return reference.FileId == context.FileId
            ? context.CurrentWorkspace.Files.FirstOrDefault(file => file.Id == reference.FileId)?.Profiles.FirstOrDefault(profile => profile.Id == reference.ProfileId)
            : null;
    }

    private void RefreshProfile(ProfileReference reference)
    {
        CredentialProfile? profile = FindProfile(reference);
        if (profile is not null)
        {
            Choice? existing = credentialBox.Items.Cast<Choice>().FirstOrDefault(item => item.Reference == reference);
            CredentialProfileKind kind = CredentialProfileKindResolver.GetKind(profile, reference.FileId, secrets.Snapshot());
            bool compatible = kind is CredentialProfileKind.UsernamePassword or CredentialProfileKind.Laps or CredentialProfileKind.SshKeyFile;
            if (!profileEditor && (existing is not null || compatible))
            {
                int index = existing is null ? -1 : credentialBox.Items.IndexOf(existing);
                bool selected = index >= 0 && credentialBox.SelectedIndex == index;
                string scope = reference.FileId is null ? "Global" :
                    $"Connection file: {context.CurrentWorkspace.Files.First(file => file.Id == reference.FileId).Name}";
                Choice updated = new($"{profile.Name} · {scope}{(compatible ? "" : " (incompatible)")}", CredentialMode.Profile, reference);
                refreshingProfile = true;
                try
                {
                    if (index < 0)
                    {
                        credentialBox.Items.Add(updated);
                    }
                    else if (!compatible && !selected)
                    {
                        credentialBox.Items.RemoveAt(index);
                    }
                    else
                    {
                        credentialBox.Items[index] = updated;
                        if (selected)
                        {
                            credentialBox.SelectedIndex = index;
                        }
                    }
                }
                finally
                {
                    refreshingProfile = false;
                }
            }
            if (context.InheritedCredentials?.Value.Reference == reference)
            {
                credentialSource.Text = $"{profile.Name} · {(reference.FileId is null ? "Global" : "Connection file")}";
            }
        }
        UpdateControls();
    }

    private const string NoCredentialsExplanation = "YACMan will not provide credentials. When connecting over RDP, the RDP client may ask for credentials.";

    private string DescribeSelection(ProfileSelection? selection)
    {
        SecretReference? reference = selection?.DirectSecret;
        LapsSettings? laps = selection?.Laps;
        if (selection?.Reference is { } profileReference)
        {
            CredentialProfile? profile = FindProfile(profileReference);
            if (profile is null)
            {
                return "The selected credential profile is missing or unavailable.";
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
        if (secret.Kind == SecretKind.SshKeyFile && laps is null)
        {
            string passphrase = secret.HasPassphrase ? (secret.ProviderId is null ? "Ask when needed" : "Saved with " + secret.ProviderId) : "None";
            return $"Username: {secret.Username}\nDomain: {secret.Domain ?? "(not set)"}\nSSH private key file: {secret.PrivateKeyPath}\nPassphrase: {passphrase}";
        }
        if (secret.Kind != SecretKind.UsernamePassword || string.IsNullOrWhiteSpace(secret.Username))
        {
            return lapsDetails + "The selected secret is not a valid username and password credential.";
        }

        return $"{lapsDetails}Username: {secret.Username}\nDomain: {secret.Domain ?? "(not set)"}";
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
        bool key = choice.Mode == CredentialMode.SshKeyFile;
        if (!gatewayToken && string.IsNullOrWhiteSpace(username.Text))
        {
            throw new ArgumentException("Enter a username for the credential.");
        }
        if (key && !Path.IsPathFullyQualified(privateKeyPath.Text.Trim()))
        {
            throw new ArgumentException("Select an SSH private key file with an absolute path.");
        }

        SecretReference reference = new(Guid.NewGuid(), context.Level == SettingsEditingLevel.Global ? null : context.FileId);
        string? user = gatewayToken ? null : username.Text.Trim();
        string? domainValue = gatewayToken || string.IsNullOrWhiteSpace(domain.Text) ? null : domain.Text.Trim();
        string? keyPath = key ? privateKeyPath.Text.Trim() : null;
        SecretKind kind = gatewayToken ? SecretKind.GatewayToken : key ? SecretKind.SshKeyFile : SecretKind.UsernamePassword;
        ProtectedSecret secret;
        if (key && !hasPassphrase.Checked)
        {
            return (new(null, reference), new(reference, kind, secretName, username: user, domain: domainValue, privateKeyPath: keyPath));
        }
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
                    : key ? "Enter a passphrase to save, or choose to ask when needed."
                    : "Enter a password to save, or choose to ask when needed.");
            }

            byte[] bytes = Encoding.UTF8.GetBytes(password.Text);
            try
            {
                using SecretValue value = new(bytes);
                secret = secrets.Protect(reference, kind, secretName, providerId, value, user, domainValue, keyPath, key);
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        else
        {
            secret = new(reference, kind, secretName, username: user, domain: domainValue, privateKeyPath: keyPath, hasPassphrase: key);
        }

        return (new(null, reference, laps), secret);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (context.Service is { } service)
            {
                service.ProfileChanged -= RefreshProfile;
            }
            password.Clear();
        }

        base.Dispose(disposing);
    }
}
