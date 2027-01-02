using System.Drawing;
using System.Windows.Forms;
using Xunit;
using YACMan.App.Connections;
using YACMan.App.Credentials;
using YACMan.Core.Secrets;
using YACMan.Core.Storage;

namespace YACMan.App.Tests;

public sealed class ModalWindowTests
{
    [Fact]
    public async Task ProfileAndOutputDialogsRemainResizableWithoutWindowButtons()
    {
        TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Thread thread = new(() =>
        {
            try
            {
                using SecretStore secrets = new([]);
                string path = Path.Combine(Path.GetTempPath(), $"YACManModalTest-{Guid.NewGuid():N}.json");
                WorkspaceSession workspace = WorkspaceSession.Load(path, new JsonFileStorage(), secrets);
                ProfileEditingService profiles = new(workspace, secrets, _ => { });
                using CredentialProfilesDialog profileDialog = new(workspace, profiles, null);
                using MissingProfileRepairDialog repairDialog = new(workspace, profiles, secrets);
                using PowerShellOutputDialog outputDialog = new("Output", "Test output");
                foreach (Form dialog in new Form[] { profileDialog, repairDialog, outputDialog })
                {
                    dialog.Show();
                    Application.DoEvents();
                    Assert.False(dialog.MinimizeBox);
                    Assert.False(dialog.MaximizeBox);
                    Assert.Equal(FormBorderStyle.Sizable, dialog.FormBorderStyle);
                    Size initial = dialog.ClientSize;
                    dialog.ClientSize = new Size(initial.Width + 100, initial.Height + 100);
                    Assert.Equal(new Size(initial.Width + 100, initial.Height + 100), dialog.ClientSize);
                    dialog.Close();
                }
                completion.SetResult();
            }
            catch (Exception ex)
            {
                completion.SetException(ex);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completion.Task;
    }
}
