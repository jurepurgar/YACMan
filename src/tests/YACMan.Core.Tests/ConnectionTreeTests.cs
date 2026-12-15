using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;
using Xunit;

namespace YACMan.Core.Tests;

public class ConnectionTreeTests
{
    private static ConnectionEntry Entry(Guid? id = null, SettingsOverrides? overrides = null) =>
        new(id ?? Guid.NewGuid(), "Server", ConnectionType.Rdp, "server.example", overrides);

    private static ConnectionGroup Branch(ConnectionGroup child, SettingsOverrides? overrides = null) =>
        new(Guid.NewGuid(), "Branch", [], overrides, groups: [child]);

    [Fact]
    public void GroupIndexValidationAndImmutableCopies()
    {
        ConnectionEntry entry = Entry();
        ConnectionGroup leaf = new(Guid.NewGuid(), "Leaf", [entry]);
        ConnectionGroup[] children = [leaf];
        ConnectionGroup root = new(Guid.NewGuid(), "Root", [], groups: children);
        children[0] = Branch(leaf);
        ConnectionDocument document = new(Guid.NewGuid(), "File", [root]);
        Assert.Same(leaf, document.FindGroup(leaf.Id));
        Assert.Same(entry, document.FindEntry(entry.Id));
        Assert.Null(document.GetParentGroupId(root.Id));
        Assert.Equal(root.Id, document.GetParentGroupId(leaf.Id));
        Assert.Throws<NotSupportedException>(() => ((IList<ConnectionGroup>)root.Groups).Clear());
        Assert.Throws<KeyNotFoundException>(() => document.FindGroup(Guid.NewGuid()));
        Assert.Throws<KeyNotFoundException>(() => document.FindEntry(root.Id));
        Assert.Throws<KeyNotFoundException>(() => document.GetParentGroupId(entry.Id));
        Assert.Throws<ArgumentException>(() => new ConnectionGroup(Guid.NewGuid(), "Mixed", [entry], groups: [leaf]));
        Assert.Throws<ArgumentException>(() => new ConnectionGroup(Guid.NewGuid(), "Null", [], groups: [null!]));
        Assert.Throws<ArgumentException>(() => new ConnectionDocument(Guid.NewGuid(), "File", [root, Branch(leaf)]));
        Assert.Throws<ArgumentException>(() => new ConnectionDocument(entry.Id, "File", [root]));
        Assert.Throws<ArgumentException>(() => new ConnectionDocument(Guid.NewGuid(), "File", [root,
            new ConnectionGroup(entry.Id, "Duplicate", [])]));
        SecretReference foreign = new(Guid.NewGuid(), Guid.NewGuid());
        ConnectionGroup invalid = Branch(new ConnectionGroup(Guid.NewGuid(), "Bad", [],
            new(credentials: new(null, foreign))));
        Assert.Throws<ArgumentException>(() => new ConnectionDocument(Guid.NewGuid(), "File", [invalid]));
    }

    [Fact]
    public void DeepDuplicateIdsAndForeignEntrySecretsAreRejected()
    {
        Guid fileId = Guid.NewGuid();
        ConnectionEntry entry = Entry();
        ConnectionGroup duplicate = new(entry.Id, "Duplicate", []);
        ConnectionGroup first = new(Guid.NewGuid(), "Leaf", [entry]);
        for (int i = 0; i < 30; i++)
        {
            first = Branch(first);
            duplicate = Branch(duplicate);
        }
        Assert.Throws<ArgumentException>(() => new ConnectionDocument(fileId, "File", [first, duplicate]));
        SecretReference foreign = new(Guid.NewGuid(), Guid.NewGuid());
        ConnectionGroup invalid = new(Guid.NewGuid(), "Leaf", [Entry(overrides: new(credentials: new(null, foreign)))]);
        for (int i = 0; i < 30; i++)
        {
            invalid = Branch(invalid);
        }

        Assert.Throws<ArgumentException>(() => new ConnectionDocument(fileId, "File", [invalid]));
    }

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
