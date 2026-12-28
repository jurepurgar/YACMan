namespace YACMan.App.Connections;

internal static class GroupOperationRunner
{
    public static Task RunAsync<T>(IReadOnlyList<T> items, int maxConcurrency, Func<T, Task> operation)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxConcurrency);
        ArgumentNullException.ThrowIfNull(operation);

        int next = -1;
        async Task RunWorkerAsync()
        {
            while (true)
            {
                int index = Interlocked.Increment(ref next);
                if (index >= items.Count)
                {
                    return;
                }
                await operation(items[index]);
            }
        }

        return Task.WhenAll(Enumerable.Range(0, Math.Min(items.Count, maxConcurrency)).Select(_ => RunWorkerAsync()));
    }
}
