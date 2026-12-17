using YACMan.Core.ConnectionTree;
using Xunit;

namespace YACMan.Core.Tests;

public sealed class ServerOrderingTests
{
    [Fact]
    public void SortsByNameOrConnectedStatusThenNameWithoutChangingEntries()
    {
        ConnectionEntry zebra = new(Guid.NewGuid(), "zebra", ConnectionType.Rdp, "z");
        ConnectionEntry alpha = new(Guid.NewGuid(), "Alpha", ConnectionType.Ssh, "a");
        ConnectionEntry beta = new(Guid.NewGuid(), "beta", ConnectionType.Rdp, "b");
        ConnectionEntry delta = new(Guid.NewGuid(), "Delta", ConnectionType.Rdp, "d");
        ConnectionEntry[] entries = [zebra, alpha, beta, delta];
        HashSet<Guid> connected = [zebra.Id, beta.Id];

        Assert.Equal([alpha, beta, delta, zebra], ServerOrdering.Order(entries, ServerSortOrder.Name, entry => connected.Contains(entry.Id)));
        Assert.Equal([beta, zebra, alpha, delta], ServerOrdering.Order(entries, ServerSortOrder.Status, entry => connected.Contains(entry.Id)));
        connected.Remove(beta.Id);
        Assert.Equal([zebra, alpha, beta, delta], ServerOrdering.Order(entries, ServerSortOrder.Status, entry => connected.Contains(entry.Id)));
        Assert.Equal([zebra, alpha, beta, delta], entries);
        Assert.Throws<ArgumentOutOfRangeException>(() => ServerOrdering.Order(entries, (ServerSortOrder)42, _ => false));
    }
}
