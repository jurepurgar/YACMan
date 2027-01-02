using System.Security;
using System.Text.Json;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;
using YACMan.Core.Storage;

namespace YACMan.App.Credentials;

internal sealed class ProfileEditingService(WorkspaceSession session, SecretStore secrets, Action<SettingsSource> navigateSource)
{
    public ConnectionWorkspace Workspace => session.Workspace;
    public SecretStore Secrets => secrets;
    public IReadOnlyList<string> McpAllowedTools => session.McpAllowedTools;
    public event Action<ProfileReference>? ProfileChanged;

    public ConnectionDocument CurrentDocument(Guid fileId) => session.Files.FirstOrDefault(file => file.Document.Id == fileId)?.Document
        ?? throw new InvalidOperationException("The connection file is no longer open.");

    public void OpenSource(SettingsSource source) => navigateSource(source);

    public Guid? EditProfile(IWin32Window owner, ProfileReference reference)
    {
        ConnectionWorkspace current = Workspace;
        CredentialProfile? profile = reference.FileId is { } fileId
            ? current.Files.FirstOrDefault(file => file.Id == fileId)?.Profiles.FirstOrDefault(item => item.Id == reference.ProfileId)
            : current.GlobalProfiles.FirstOrDefault(item => item.Id == reference.ProfileId);
        if (profile is null)
        {
            MessageBox.Show(owner, "The selected profile is no longer available.", "Edit profile", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return null;
        }
        return EditProfile(owner, current, reference.FileId, profile);
    }

    public Guid? AddProfile(IWin32Window owner, Guid? fileId) => EditProfile(owner, Workspace, fileId, null);

    private Guid? EditProfile(IWin32Window owner, ConnectionWorkspace current, Guid? fileId, CredentialProfile? profile)
    {
        using CredentialProfileEditDialog dialog = new(current, secrets, fileId, profile);
        if (dialog.ShowDialog(owner) != DialogResult.OK || dialog.Result is not { } result)
        {
            return null;
        }
        try
        {
            session.SaveProfile(fileId, result, dialog.NewSecret);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException or NotSupportedException or SecurityException or KeyNotFoundException)
        {
            MessageBox.Show(owner, ex.Message, "Profile could not be saved", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return null;
        }
        ProfileChanged?.Invoke(new(result.Id, fileId));
        return result.Id;
    }
}
