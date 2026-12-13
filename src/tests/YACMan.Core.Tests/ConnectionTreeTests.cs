using YACMan.Core.ConnectionTree;
using Xunit;

namespace YACMan.Core.Tests;

public class ConnectionTreeTests
{
    private static ConnectionEntry Entry(Guid? id = null) =>
        new(id ?? Guid.NewGuid(), "Server", ConnectionType.Rdp, "server.example");

    [Fact]
    public void EffectiveProfileIsNullWhenNoProfileIsAssigned()
    {
        ConnectionEntry entry = Entry();
        ConnectionDocument document = new(Guid.NewGuid(), "File", [new ConnectionGroup(Guid.NewGuid(), "Root", [entry])]);
        ConnectionWorkspace workspace = new([document]);
        Assert.Null(workspace.ResolveCredentials(document.Id, entry.Id));
    }

    [Fact]
    public void EffectiveProfileRejectsUnknownNode()
    {
        ConnectionDocument document = new(Guid.NewGuid(), "File", []);
        ConnectionWorkspace workspace = new([document]);
        Assert.Throws<KeyNotFoundException>(() => workspace.ResolveCredentials(document.Id, Guid.NewGuid()));
    }

    [Fact]
    public void DocumentRejectsDuplicateNodeIdsEvenAcrossGroups()
    {
        Guid id = Guid.NewGuid();
        ConnectionGroup first = new(Guid.NewGuid(), "First", [Entry(id: id)]);
        ConnectionGroup second = new(Guid.NewGuid(), "Second", [Entry(id: id)]);
        Assert.Throws<ArgumentException>(() => new ConnectionDocument(Guid.NewGuid(), "File", [first, second]));
    }

    [Fact]
    public void DocumentRejectsSameNodeInMultipleLocations()
    {
        ConnectionEntry entry = Entry();
        ConnectionGroup first = new(Guid.NewGuid(), "First", [entry]);
        ConnectionGroup second = new(Guid.NewGuid(), "Second", [entry]);
        Assert.Throws<ArgumentException>(() => new ConnectionDocument(Guid.NewGuid(), "File", [first, second]));
    }

    [Fact]
    public void GroupCopiesItsChildren()
    {
        ConnectionEntry original = Entry();
        ConnectionEntry[] entries = [original];
        ConnectionGroup group = new(Guid.NewGuid(), "Root", entries);
        entries[0] = Entry();
        Assert.Same(original, Assert.Single(group.Entries));
        Assert.Throws<NotSupportedException>(() => ((IList<ConnectionEntry>)group.Entries).Add(Entry()));
    }

    [Fact]
    public void EntryRetainsCommonSettings()
    {
        ConnectionEntry entry = new(Guid.NewGuid(), "Server", ConnectionType.Rdp, "server.example", notes: "notes");
        Assert.Equal(ConnectionType.Rdp, entry.ConnectionType);
        Assert.Equal("Server", entry.Name);
        Assert.Equal("server.example", entry.Host);
        Assert.Equal("notes", entry.Notes);
    }

    [Fact]
    public void ConstructorsRejectInvalidIdentifiersAndNames()
    {
        Assert.Throws<ArgumentException>(() => new ConnectionGroup(Guid.Empty, "Root", []));
        Assert.Throws<ArgumentException>(() => new ConnectionGroup(Guid.NewGuid(), " ", []));
        Assert.Throws<ArgumentException>(() => new ProfileReference(Guid.Empty));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ConnectionEntry(Guid.NewGuid(), "Server", (ConnectionType)123, "host"));
        Assert.Throws<ArgumentException>(() => new ConnectionEntry(Guid.NewGuid(), "Server", ConnectionType.Rdp, " "));
    }

    [Fact]
    public void ConstructorsRejectNullChildren()
    {
        Assert.Throws<ArgumentNullException>(() => new ConnectionGroup(Guid.NewGuid(), "Root", null!));
        Assert.Throws<ArgumentException>(() => new ConnectionGroup(Guid.NewGuid(), "Root", [null!]));
        Assert.Throws<ArgumentNullException>(() => new ConnectionDocument(Guid.NewGuid(), "File", null!));
    }
}
