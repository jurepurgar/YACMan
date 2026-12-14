using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;

namespace YACMan.Core.Storage;

public sealed class ConnectionFileData
{
    public ConnectionFileData(ConnectionDocument document, IEnumerable<ProtectedSecret> secrets)
    {
        ArgumentNullException.ThrowIfNull(document);
        Document = document;
        Secrets = StorageValidation.CopySecrets(secrets, document.Id);
    }

    public ConnectionDocument Document { get; }
    public IReadOnlyList<ProtectedSecret> Secrets { get; }
}

public sealed class GlobalData
{
    public GlobalData(SettingsOverrides defaults, IEnumerable<CredentialProfile> profiles,
        IEnumerable<ProtectedSecret> secrets, IEnumerable<string> openFiles)
    {
        ArgumentNullException.ThrowIfNull(defaults);
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(openFiles);
        // Reuse workspace validation for global profile scope and duplicate identities.
        ConnectionWorkspace workspace = new([], defaults, profiles);
        Defaults = workspace.GlobalDefaults;
        Profiles = workspace.GlobalProfiles;
        Secrets = StorageValidation.CopySecrets(secrets, null);
        string[] paths = [.. openFiles];
        if (Array.Exists(paths, static path => string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)))
        {
            throw new ArgumentException("Open file paths must be absolute.", nameof(openFiles));
        }

        OpenFiles = Array.AsReadOnly(paths);
    }

    public SettingsOverrides Defaults { get; }
    public IReadOnlyList<CredentialProfile> Profiles { get; }
    public IReadOnlyList<ProtectedSecret> Secrets { get; }
    public IReadOnlyList<string> OpenFiles { get; }
}

internal static class StorageValidation
{
    public static IReadOnlyList<ProtectedSecret> CopySecrets(IEnumerable<ProtectedSecret> secrets, Guid? fileId)
    {
        ArgumentNullException.ThrowIfNull(secrets);
        ProtectedSecret[] copy = [.. secrets];
        HashSet<SecretReference> references = [];
        foreach (ProtectedSecret secret in copy)
        {
            if (secret is null || secret.Reference.FileId != fileId || !references.Add(secret.Reference))
            {
                throw new ArgumentException("Secrets must have unique references in the correct scope.", nameof(secrets));
            }
        }
        return Array.AsReadOnly(copy);
    }
}

public sealed class UnsupportedFileVersionException(string path, int version, int supportedVersion)
    : IOException($"File '{path}' has version {version}, but this application supports up to version {supportedVersion}.")
{
    public int Version { get; } = version;
    public int SupportedVersion { get; } = supportedVersion;
}
