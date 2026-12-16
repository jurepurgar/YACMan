using System.Text.Json;
using YACMan.Core.ConnectionSettings.Ssh;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;

namespace YACMan.Core.Storage;

public sealed record FileRestoreFailure(string Path, Exception Error);
public sealed record RestoredConnectionFile(string Path, ConnectionDocument Document, IReadOnlyList<SshHostKey> HostKeys)
{
    public RestoredConnectionFile(string path, ConnectionDocument document) : this(path, document, []) { }
}

public sealed class WorkspaceRestoreResult
{
    internal WorkspaceRestoreResult(ApplicationData application, ConnectionWorkspace workspace,
        IReadOnlyList<ProtectedSecret> secrets, IReadOnlyList<FileRestoreFailure> failures,
        IReadOnlyList<RestoredConnectionFile> files)
    {
        Application = application;
        Workspace = workspace;
        Secrets = secrets;
        Failures = failures;
        Files = files;
    }

    public ApplicationData Application { get; }
    public ConnectionWorkspace Workspace { get; }
    public IReadOnlyList<ProtectedSecret> Secrets { get; }
    public IReadOnlyList<FileRestoreFailure> Failures { get; }
    public IReadOnlyList<RestoredConnectionFile> Files { get; }
}

public sealed class WorkspaceRestore(JsonFileStorage storage)
{
    public WorkspaceRestoreResult Restore(string applicationFilePath)
    {
        ArgumentNullException.ThrowIfNull(storage);
        return Restore(storage.LoadApplication(applicationFilePath));
    }

    public WorkspaceRestoreResult Restore(ApplicationData application)
    {
        ArgumentNullException.ThrowIfNull(storage);
        ArgumentNullException.ThrowIfNull(application);
        GlobalData global = application.Settings;
        List<ConnectionDocument> documents = [];
        List<RestoredConnectionFile> files = [];
        List<ProtectedSecret> secrets = [.. global.Secrets];
        List<FileRestoreFailure> failures = [];
        HashSet<Guid> fileIds = [];
        foreach (string path in application.Session.OpenFiles)
        {
            try
            {
                ConnectionFileData file = storage.LoadConnection(path);
                if (!fileIds.Add(file.Document.Id))
                {
                    failures.Add(new(path, new InvalidDataException($"File ID {file.Document.Id} is already open.")));
                    continue;
                }
                documents.Add(file.Document);
                files.Add(new(path, file.Document, file.HostKeys));
                secrets.AddRange(file.Secrets);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
            {
                failures.Add(new(path, exception));
            }
        }
        ConnectionWorkspace workspace = new(documents, global.Defaults, global.Profiles);
        return new(application, workspace, secrets.AsReadOnly(), failures.AsReadOnly(), files.AsReadOnly());
    }
}
