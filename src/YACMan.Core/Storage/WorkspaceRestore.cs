using System.Text.Json;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;

namespace YACMan.Core.Storage;

public sealed record FileRestoreFailure(string Path, Exception Error);
public sealed record RestoredConnectionFile(string Path, ConnectionDocument Document);

public sealed class WorkspaceRestoreResult
{
    internal WorkspaceRestoreResult(GlobalData global, ConnectionWorkspace workspace,
        IReadOnlyList<ProtectedSecret> secrets, IReadOnlyList<FileRestoreFailure> failures,
        IReadOnlyList<RestoredConnectionFile> files)
    {
        Global = global;
        Workspace = workspace;
        Secrets = secrets;
        Failures = failures;
        Files = files;
    }

    public GlobalData Global { get; }
    public ConnectionWorkspace Workspace { get; }
    public IReadOnlyList<ProtectedSecret> Secrets { get; }
    public IReadOnlyList<FileRestoreFailure> Failures { get; }
    public IReadOnlyList<RestoredConnectionFile> Files { get; }
}

public sealed class WorkspaceRestore(JsonFileStorage storage)
{
    public WorkspaceRestoreResult Restore(string globalFilePath)
    {
        ArgumentNullException.ThrowIfNull(storage);
        GlobalData global = storage.LoadGlobal(globalFilePath);
        List<ConnectionDocument> documents = [];
        List<RestoredConnectionFile> files = [];
        List<ProtectedSecret> secrets = [.. global.Secrets];
        List<FileRestoreFailure> failures = [];
        HashSet<Guid> fileIds = [];
        foreach (string path in global.OpenFiles)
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
                files.Add(new(path, file.Document));
                secrets.AddRange(file.Secrets);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
            {
                failures.Add(new(path, exception));
            }
        }
        ConnectionWorkspace workspace = new(documents, global.Defaults, global.Profiles);
        return new(global, workspace, secrets.AsReadOnly(), failures.AsReadOnly(), files.AsReadOnly());
    }
}
