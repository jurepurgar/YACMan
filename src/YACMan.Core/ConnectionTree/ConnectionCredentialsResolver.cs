using YACMan.Core.Secrets;

namespace YACMan.Core.ConnectionTree;

public sealed class ConnectionCredentialsResolver
{
    private readonly SecretStore secrets;

    public ConnectionCredentialsResolver(SecretStore secrets)
    {
        ArgumentNullException.ThrowIfNull(secrets);
        this.secrets = secrets;
    }

    public async ValueTask<ResolvedCredentials?> ResolveAsync(ConnectionWorkspace workspace, Guid fileId, Guid entryId,
        Func<SecretPrompt, CancellationToken, ValueTask<SecretValue?>> prompt, CancellationToken cancellationToken = default)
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

        ProfileSelection? selection = workspace.ResolveCredentials(fileId, entryId)?.Value;
        if (selection is null)
        {
            return new(null, null, null);
        }

        if (selection.Laps is not null)
        {
            throw new NotSupportedException("LAPS lookup is not yet implemented.");
        }

        SecretReference? reference = selection.DirectSecret;
        if (selection.Reference is not null)
        {
            CredentialProfile profile = workspace.ResolveProfile(fileId, entryId)
                ?? throw new InvalidOperationException("The selected credential profile is unavailable.");
            if (profile.Laps is not null)
            {
                throw new NotSupportedException("LAPS lookup is not yet implemented.");
            }

            reference = profile.Secret ?? throw new InvalidOperationException("The credential profile has no secret configured.");
        }
        if (reference is null)
        {
            return new(null, null, null);
        }

        ProtectedSecret secret = secrets.Snapshot().FirstOrDefault(item => item.Reference == reference)
            ?? throw new InvalidOperationException("The selected credential secret is missing.");
        if (secret.Kind != SecretKind.UsernamePassword || string.IsNullOrWhiteSpace(secret.Username))
        {
            throw new InvalidOperationException("The selected secret is not a valid username and password credential.");
        }

        SecretValue? value = await secrets.ResolveAsync(reference, prompt, cancellationToken).ConfigureAwait(false);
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

            return new(secret.Username, secret.Domain, value);
        }
        catch
        {
            value.Dispose();
            throw;
        }
    }
}

public sealed class ResolvedCredentials(string? username, string? domain, SecretValue? password) : IDisposable
{
    public string? Username { get; } = username;
    public string? Domain { get; } = domain;
    public SecretValue? Password { get; } = password;
    public void Dispose() => Password?.Dispose();
}
