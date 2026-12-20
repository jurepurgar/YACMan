namespace YACMan.App;

internal enum QuickConnectProtocol { Rdp, Ssh, PowerShell }

internal sealed record TreeSelection(Guid FileId, Guid? GroupId, Guid? EntryId);
