using YACMan.Rdp;

namespace YACMan.App;

public partial class MainForm
{
    private sealed record TreeSelection(Guid FileId, Guid? GroupId, Guid? EntryId);

    private sealed class SessionState(TreeSelection selection, RdpSessionView view, string displayName)
    {
        public TreeSelection Selection { get; } = selection;
        public RdpSessionView View { get; } = view;
        public string DisplayName { get; set; } = displayName;
        public bool Connected { get; set; }
        public bool CleanupPending { get; set; }
        public bool CleanupFailed { get; set; }
    }
}
