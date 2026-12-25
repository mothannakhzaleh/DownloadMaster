namespace DownloadMaster.Services;

/// <summary>
/// Counts running downloads per queue and lets the next one in when a slot frees up, first come first
/// served. Limits can change at any time: raising one starts waiting downloads at once, lowering one
/// lets running downloads finish.
/// </summary>
public sealed class DownloadSlots
{
    /// <summary>A queue's counters; the download that got a slot keeps it to give the slot back.</summary>
    public sealed class Slot
    {
        internal QueueState State = null!;
    }

    internal sealed class QueueState
    {
        public int Limit = 1;
        public int Active;
        public readonly HashSet<Slot> Slots = [];
        public readonly LinkedList<TaskCompletionSource<Slot>> Waiting = new();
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

    /// <summary>
    /// Follows renamed and deleted queues: <paramref name="newName"/> tells where each queue goes. Running
    /// downloads count against the queue they end up in, so its limit holds.
    /// </summary>
    public void Remap(Func<string, string> newName)
    {
        lock (_lock)
        {
            var old = _queues.ToList();
            _queues.Clear();
            foreach (var (name, state) in old)
            {
                var target = newName(name);
                if (_queues.TryAdd(target, state))
                    continue;

                var kept = _queues[target];
                kept.Active += state.Active;
                foreach (var slot in state.Slots)
                    slot.State = kept;
                kept.Slots.UnionWith(state.Slots);
                while (state.Waiting.First is { } node)
                {
                    state.Waiting.RemoveFirst();
                    kept.Waiting.AddLast(node);
                }
            }
        }
    }

    /// <summary>Waits for a slot. When it throws, no slot was taken.</summary>
    public async Task<Slot> AcquireAsync(string queue, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        LinkedListNode<TaskCompletionSource<Slot>> node;
        lock (_lock)
        {
            var state = Get(queue);
            if (state.Active < state.Limit && state.Waiting.Count == 0)
                return Take(state);

            node = state.Waiting.AddLast(new TaskCompletionSource<Slot>(TaskCreationOptions.RunContinuationsAsynchronously));
        }

        await using (ct.Register(() =>
        {
            lock (_lock)
            {
                // Already granted: the caller owns the slot and notices the cancellation itself.
                if (node.List is null)
                    return;
                node.List.Remove(node);
            }

            node.Value.TrySetCanceled(ct);
        }))
        {
            return await node.Value.Task;
        }
    }

    public void Release(Slot slot)
    {
        lock (_lock)
        {
            var state = slot.State;
            if (!state.Slots.Remove(slot))
                return;
            state.Active--;
            Pump(state);
        }
    }

    private QueueState Get(string queue)
    {
        if (!_queues.TryGetValue(queue, out var state))
            _queues[queue] = state = new QueueState();
        return state;
    }

    private static Slot Take(QueueState state)
    {
        var slot = new Slot { State = state };
        state.Slots.Add(slot);
        state.Active++;
        return slot;
    }

    private static void Pump(QueueState state)
    {
        while (state.Active < state.Limit && state.Waiting.First is { } next)
        {
            state.Waiting.RemoveFirst();
            next.Value.TrySetResult(Take(state));
        }
    }
}
