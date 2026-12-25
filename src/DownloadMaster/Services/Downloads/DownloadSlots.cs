namespace DownloadMaster.Services;

/// <summary>
/// Counts running downloads per queue and lets the next one in when a slot frees up, first come first
/// served. Limits can change at any time: raising one starts waiting downloads at once, lowering one
/// lets running downloads finish.
/// </summary>
public sealed class DownloadSlots
{
    private sealed class QueueState
    {
        public int Limit = 1;
        public int Active;
        public readonly LinkedList<TaskCompletionSource> Waiting = new();
    }

    private readonly object _lock = new();
    private readonly Dictionary<string, QueueState> _queues = new(StringComparer.OrdinalIgnoreCase);

    public void SetLimit(string queue, int limit)
    {
        lock (_lock)
        {
            var state = Get(queue);
            state.Limit = Math.Max(1, limit);
            Pump(state);
        }
    }

    public int ActiveIn(string queue)
    {
        lock (_lock)
            return Get(queue).Active;
    }

    /// <summary>Waits for a slot. When it throws, no slot was taken.</summary>
    public async Task AcquireAsync(string queue, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        LinkedListNode<TaskCompletionSource> node;
        QueueState state;
        lock (_lock)
        {
            state = Get(queue);
            if (state.Active < state.Limit && state.Waiting.Count == 0)
            {
                state.Active++;
                return;
            }

            node = state.Waiting.AddLast(new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        }

        await using (ct.Register(() =>
        {
            lock (_lock)
            {
                // Already granted: the caller owns the slot and notices the cancellation itself.
                if (node.List is null)
                    return;
                state.Waiting.Remove(node);
            }

            node.Value.TrySetCanceled(ct);
        }))
        {
            await node.Value.Task;
        }
    }

    public void Release(string queue)
    {
        lock (_lock)
        {
            var state = Get(queue);
            state.Active = Math.Max(0, state.Active - 1);
            Pump(state);
        }
    }

    private QueueState Get(string queue)
    {
        if (!_queues.TryGetValue(queue, out var state))
            _queues[queue] = state = new QueueState();
        return state;
    }

    private static void Pump(QueueState state)
    {
        while (state.Active < state.Limit && state.Waiting.First is { } next)
        {
            state.Waiting.RemoveFirst();
            state.Active++;
            next.Value.TrySetResult();
        }
    }
}
