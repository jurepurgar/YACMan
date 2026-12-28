using System.Collections.Concurrent;
using Xunit;
using YACMan.App.Connections;

namespace YACMan.PowerShell.Tests;

public sealed class GroupOperationRunnerTests
{
    [Fact]
    public async Task RunsAtMostTenOperationsAndStartsNextWhenOneFinishes()
    {
        TaskCompletionSource[] releases = Enumerable.Range(0, 25)
            .Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        TaskCompletionSource eleventhStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ConcurrentBag<int> started = [];
        int active = 0;
        int maxActive = 0;
        Task running = GroupOperationRunner.RunAsync(Enumerable.Range(0, 25).ToArray(), 10, async index =>
        {
            int count = Interlocked.Increment(ref active);
            lock (started)
            {
                maxActive = Math.Max(maxActive, count);
            }
            started.Add(index);
            if (started.Count >= 11)
            {
                eleventhStarted.TrySetResult();
            }
            try
            {
                await releases[index].Task;
            }
            finally
            {
                Interlocked.Decrement(ref active);
            }
        });

        try
        {
            Assert.Equal(10, started.Count);
            releases[0].SetResult();
            await eleventhStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.Equal(10, maxActive);
        }
        finally
        {
            foreach (TaskCompletionSource release in releases)
            {
                release.TrySetResult();
            }
            await running;
        }

        Assert.Equal(25, started.Count);
        Assert.Equal(25, started.Distinct().Count());
        Assert.Equal(0, active);
    }

    [Fact]
    public async Task EmptyGroupDoesNotInvokeOperation()
    {
        bool invoked = false;
        await GroupOperationRunner.RunAsync(Array.Empty<int>(), 10, _ =>
        {
            invoked = true;
            return Task.CompletedTask;
        });
        Assert.False(invoked);
    }
}
