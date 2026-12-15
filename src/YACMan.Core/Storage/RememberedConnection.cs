namespace YACMan.Core.Storage;

public sealed record RememberedConnection
{
    public RememberedConnection(Guid fileId, Guid entryId)
    {
        if (fileId == Guid.Empty || entryId == Guid.Empty)
        {
            throw new ArgumentException("Remembered connection IDs cannot be empty.");
        }
        FileId = fileId;
        EntryId = entryId;
    }

    public Guid FileId { get; }
    public Guid EntryId { get; }
}
