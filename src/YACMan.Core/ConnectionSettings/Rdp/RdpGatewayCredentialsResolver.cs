using System.Text;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;

namespace YACMan.Core.ConnectionSettings.Rdp;

public static class RdpGatewayCredentialsResolver
{
    public static RdpGatewaySettings ResolveProfile(ConnectionWorkspace workspace, Guid fileId, RdpGatewaySettings settings, SecretStore secrets)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(secrets);
        if (settings.Usage == RdpGatewayUsage.Never || settings.Credentials is not (RdpGatewayCredentials.Profile or RdpGatewayCredentials.AccessToken))
        {
            return settings;
        }
        ProfileReference reference = settings.Profile ?? throw new InvalidOperationException("The gateway profile is not configured.");
        CredentialProfile profile = FindProfile(workspace, fileId, reference);
        RdpGatewayCredentials credentials = CredentialProfileKindResolver.GetKind(profile, reference.FileId, secrets.Snapshot()) switch
        {
            CredentialProfileKind.UsernamePassword => RdpGatewayCredentials.Profile,
            CredentialProfileKind.GatewayToken => RdpGatewayCredentials.AccessToken,
            CredentialProfileKind.Laps => throw new InvalidOperationException("LAPS profiles cannot be used for RD Gateway authentication."),
            _ => throw new InvalidOperationException("The gateway credential profile has no supported secret in its scope.")
        };
        return credentials == settings.Credentials ? settings : new(settings.Usage, settings.Hostname, credentials, reference);
    }

    public static async ValueTask<ResolvedCredentials?> ResolvePasswordAsync(ConnectionWorkspace workspace, Guid fileId,
        RdpGatewaySettings settings, SecretStore secrets,
        Func<SecretPrompt, CancellationToken, ValueTask<SecretValue?>> prompt, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(secrets);
        ArgumentNullException.ThrowIfNull(prompt);
        if (settings.Credentials is not (RdpGatewayCredentials.Profile or RdpGatewayCredentials.DirectPassword))
        {
            throw new ArgumentException("Gateway password credentials must select a password source.", nameof(settings));
        }
        SecretReference secretReference = ResolveSecretReference(workspace, fileId, settings);
        ProtectedSecret secret = secrets.Snapshot().FirstOrDefault(item => item.Reference == secretReference)
            ?? throw new InvalidOperationException("The gateway credential secret is missing.");
        if (secret.Kind != SecretKind.UsernamePassword || string.IsNullOrWhiteSpace(secret.Username))
        {
            throw new InvalidOperationException("The gateway credentials do not contain a valid username and password.");
        }
        SecretValue? value = await secrets.ResolveAsync(secretReference, prompt, cancellationToken, workspace.GetSecretProtectionConfiguration(secret)).ConfigureAwait(false);
        if (value is null)
        {
            return null;
        }
        try
        {
            if (!secrets.Snapshot().Any(item => ReferenceEquals(item, secret)))
            {
                throw new InvalidOperationException("The gateway credential secret changed during resolution.");
            }
            return new(secret.Username, secret.Domain, value);
        }
        catch
        {
            value.Dispose();
            throw;
        }
    }

    public static async ValueTask<SecretValue?> ResolveTokenAsync(ConnectionWorkspace workspace, Guid fileId,
        RdpGatewaySettings settings, SecretStore secrets,
        Func<SecretPrompt, CancellationToken, ValueTask<SecretValue?>> prompt, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(secrets);
        ArgumentNullException.ThrowIfNull(prompt);
        if (settings.Credentials is not (RdpGatewayCredentials.AccessToken or RdpGatewayCredentials.DirectToken))
        {
            throw new ArgumentException("Gateway access-token credentials must select a token source.", nameof(settings));
        }
        SecretReference secretReference = ResolveSecretReference(workspace, fileId, settings);
        ProtectedSecret secret = secrets.Snapshot().FirstOrDefault(item => item.Reference == secretReference)
            ?? throw new InvalidOperationException("The gateway access-token secret is missing.");
        if (secret.Kind != SecretKind.GatewayToken)
        {
            throw new InvalidOperationException("The gateway credentials do not contain an access token.");
        }
        async ValueTask<SecretValue?> PromptValidToken(SecretPrompt request, CancellationToken token)
        {
            SecretValue? prompted = await prompt(request, token).ConfigureAwait(false);
            if (prompted is null)
            {
                return null;
            }
            try
            {
                ValidateToken(prompted);
                return prompted;
            }
            catch
            {
                prompted.Dispose();
                throw;
            }
        }
        SecretValue? value = await secrets.ResolveAsync(secretReference, PromptValidToken, cancellationToken, workspace.GetSecretProtectionConfiguration(secret)).ConfigureAwait(false);
        if (value is null)
        {
            return null;
        }
        try
        {
            if (!secrets.Snapshot().Any(item => ReferenceEquals(item, secret)))
            {
                throw new InvalidOperationException("The gateway access-token secret changed during resolution.");
            }
            ValidateToken(value);
            return value;
        }
        catch
        {
            value.Dispose();
            throw;
        }
    }

    private static CredentialProfile FindProfile(ConnectionWorkspace workspace, Guid fileId, ProfileReference reference)
    {
        ConnectionDocument file = workspace.Files.FirstOrDefault(item => item.Id == fileId)
            ?? throw new KeyNotFoundException("The selected connection file is not open.");
        IReadOnlyList<CredentialProfile> profiles = reference.FileId is null ? workspace.GlobalProfiles
            : reference.FileId == fileId ? file.Profiles
            : throw new InvalidOperationException("The gateway profile belongs to a different connection file.");
        return profiles.FirstOrDefault(item => item.Id == reference.ProfileId)
            ?? throw new InvalidOperationException("The gateway credential profile is unavailable.");
    }

    private static SecretReference ResolveSecretReference(ConnectionWorkspace workspace, Guid fileId, RdpGatewaySettings settings)
    {
        if (settings.DirectSecret is { } direct)
        {
            if (!workspace.Files.Any(item => item.Id == fileId))
            {
                throw new KeyNotFoundException("The selected connection file is not open.");
            }
            if (direct.FileId is not null && direct.FileId != fileId)
            {
                throw new InvalidOperationException("The gateway secret belongs to a different connection file.");
            }
            return direct;
        }
        ProfileReference reference = settings.Profile ?? throw new InvalidOperationException("The gateway profile is not configured.");
        CredentialProfile profile = FindProfile(workspace, fileId, reference);
        if (profile.Laps is not null || profile.Secret is not { } secret || secret.FileId != reference.FileId)
        {
            throw new InvalidOperationException("The gateway profile does not contain a supported secret in its scope.");
        }
        return secret;
    }

    private static void ValidateToken(SecretValue value)
    {
        ReadOnlySpan<byte> bytes = value.Bytes.Span;
        if (bytes.IsEmpty || bytes.Contains((byte)0))
        {
            throw new InvalidOperationException("The gateway access token cannot be empty or contain a null character.");
        }
        _ = new UTF8Encoding(false, true).GetCharCount(bytes);
    }
}
