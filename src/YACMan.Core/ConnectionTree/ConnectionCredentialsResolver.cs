using YACMan.Abstractions.Credentials;
using YACMan.Core.Secrets;

namespace YACMan.Core.ConnectionTree;

public sealed class ConnectionCredentialsResolver
{
    public const string LapsSourceId = "laps";

    private readonly SecretStore secrets;
    private readonly IReadOnlyList<IExternalCredentialBinding> bindings;

    public ConnectionCredentialsResolver(SecretStore secrets, IEnumerable<IExternalCredentialBinding>? bindings = null)
    {
        ArgumentNullException.ThrowIfNull(secrets);
        this.secrets = secrets;
        this.bindings = bindings?.ToArray() ?? [];
    }

    public async ValueTask<ResolvedCredentials?> ResolveAsync(ConnectionWorkspace workspace, Guid fileId, Guid entryId,
        Func<SecretPrompt, CancellationToken, ValueTask<SecretValue?>> prompt, CancellationToken cancellationToken = default,
        Action<string>? externalSourceStarting = null, bool allowSshPrivateKey = false, ProfileReference? profileOverride = null)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(prompt);
        cancellationToken.ThrowIfCancellationRequested();
        ConnectionDocument file = workspace.Files.FirstOrDefault(item => item.Id == fileId)
            ?? throw new KeyNotFoundException($"File ID {fileId} is not open.");
        if (!file.EntriesById.ContainsKey(entryId))
        {
            throw new KeyNotFoundException($"Entry ID {entryId} is not in this file.");
        }

        ProfileSelection? selection = profileOverride is null
            ? workspace.ResolveCredentials(fileId, entryId)?.Value : new(profileOverride);
        if (selection is null)
        {
            return new(null, null, null);
        }

        string host = file.FindEntry(entryId).Host;
        if (GetExternalSource(selection.Laps, selection.DirectSecret) is { } external)
        {
            externalSourceStarting?.Invoke(external.SourceId);
            return await ResolveExternalAsync(workspace, external, host, prompt, cancellationToken).ConfigureAwait(false);
        }

        SecretReference? reference = selection.DirectSecret;
        if (selection.Reference is not null)
        {
            CredentialProfile profile = workspace.ResolveProfileReference(fileId, selection.Reference);
            if (GetExternalSource(profile.Laps, profile.Secret) is { } profileExternal)
            {
                externalSourceStarting?.Invoke(profileExternal.SourceId);
                return await ResolveExternalAsync(workspace, profileExternal, host, prompt, cancellationToken).ConfigureAwait(false);
            }

            reference = profile.Secret ?? throw new InvalidOperationException("The credential profile has no secret configured.");
        }
        if (reference is null)
        {
            return new(null, null, null);
        }

        ProtectedSecret secret = secrets.Snapshot().FirstOrDefault(item => item.Reference == reference)
            ?? throw new InvalidOperationException("The selected credential secret is missing.");
        if (secret.Kind == SecretKind.SshKeyFile && !allowSshPrivateKey)
        {
            throw new InvalidOperationException("SSH private key credentials are not supported for this connection.");
        }
        if ((secret.Kind != SecretKind.UsernamePassword && secret.Kind != SecretKind.SshKeyFile) ||
            string.IsNullOrWhiteSpace(secret.Username))
        {
            throw new InvalidOperationException("The selected secret is not a valid connection credential.");
        }
        if (secret.Kind == SecretKind.SshKeyFile && !secret.HasPassphrase)
        {
            return new(secret.Username, secret.Domain, null, privateKeyPath: secret.PrivateKeyPath);
        }

        SecretValue? value = await secrets.ResolveAsync(reference, prompt, cancellationToken, workspace.GetSecretProtectionConfiguration(secret)).ConfigureAwait(false);
        if (value is null)
        {
            return null;
        }

        try
        {
            if (!secrets.Snapshot().Any(item => ReferenceEquals(item, secret)))
            {
                throw new InvalidOperationException("The selected credential secret changed during resolution.");
            }

            return new(secret.Username, secret.Domain, value, privateKeyPath: secret.PrivateKeyPath);
        }
        catch
        {
            value.Dispose();
            throw;
        }
    }

    // The only place that maps stored settings to a source ID; new external sources are added here.
    private static ExternalSourceSelection? GetExternalSource(LapsSettings? laps, SecretReference? lookupSecret) =>
        laps is null ? null : new("laps", laps, lookupSecret, !laps.UseCurrentAccount);

    private async ValueTask<ResolvedCredentials?> ResolveExternalAsync(ConnectionWorkspace workspace, ExternalSourceSelection selection, string host,
        Func<SecretPrompt, CancellationToken, ValueTask<SecretValue?>> prompt, CancellationToken cancellationToken)
    {
        IExternalCredentialBinding binding = bindings.FirstOrDefault(item => item.SourceId == selection.SourceId)
            ?? throw new NotSupportedException($"The '{selection.SourceId}' credential source is not available.");
        SecretValue? lookupPassword = null;
        try
        {
            ExternalLookupIdentity? identity = null;
            if (selection.UsesLookupSecret)
            {
                SecretReference reference = selection.LookupSecret
                    ?? throw new InvalidOperationException("The lookup credential is not configured.");
                ProtectedSecret secret = secrets.Snapshot().FirstOrDefault(item => item.Reference == reference)
                    ?? throw new InvalidOperationException("The selected credential secret is missing.");
                if (secret.Kind != SecretKind.UsernamePassword || string.IsNullOrWhiteSpace(secret.Username))
                {
                    throw new InvalidOperationException("The selected secret is not a valid username and password credential.");
                }

                lookupPassword = await secrets.ResolveAsync(reference, prompt, cancellationToken, workspace.GetSecretProtectionConfiguration(secret)).ConfigureAwait(false);
                if (lookupPassword is null)
                {
                    return null;
                }

                identity = new(secret.Username, secret.Domain, lookupPassword.Bytes);
            }

            using ExternalCredential external = await binding.GetCredentialAsync(host, selection.Settings, identity, cancellationToken)
                .ConfigureAwait(false);
            return new(external.Username, external.Domain, new SecretValue(external.Password.Span), external.Metadata);
        }
        finally
        {
            lookupPassword?.Dispose();
        }
    }
}

public sealed class ResolvedCredentials(string? username, string? domain, SecretValue? password,
    ExternalCredentialMetadata? metadata = null, string? privateKeyPath = null) : IDisposable
{
    public string? Username { get; } = username;
    public string? Domain { get; } = domain;
    public SecretValue? Password { get; } = password;
    public string? PrivateKeyPath { get; } = privateKeyPath;
    // Set only for credentials retrieved from an external source.
    public ExternalCredentialMetadata? Metadata { get; } = metadata;
    public void Dispose() => Password?.Dispose();
}
