// SPDX-License-Identifier: MIT
// Waiting artwork is expendable. Dispatched artwork retains its key until the
// exact result owner is acknowledged, even when the visible scene has changed.
#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

/// <summary>Godot-free bounded scheduling and ownership for artwork jobs.</summary>
public sealed class EnhancedArtworkQueue<T>
{
    public readonly record struct Ticket(long Id, string Key, T Job);
    private enum State { Waiting, Reserved, Active, Completed }
    private sealed class Entry
    {
        public Ticket Ticket;
        public State State;
        public bool Prefetch;
    }

    private readonly object gate = new();
    private readonly Func<T, string> keyOf;
    private readonly Func<T, bool> prefetchOf;
    private readonly Func<T, T> promote;
    private readonly int demandCapacity, prefetchCapacity, outstandingCapacity;
    private readonly Dictionary<string, Entry> owners = new(StringComparer.Ordinal);
    private readonly List<Entry> waiting = new();
    private readonly HashSet<string> demanded = new(StringComparer.Ordinal);
    private readonly HashSet<string> forecast = new(StringComparer.Ordinal);
    private long lastId;

    /// <param name="promote">Pure callback preserving the key and clearing the prefetch flag.</param>
    public EnhancedArtworkQueue(Func<T, string> keyOf, Func<T, bool> prefetchOf,
        Func<T, T> promote, int demandCapacity = 4, int prefetchCapacity = 2,
        int outstandingCapacity = 4)
    {
        this.keyOf = keyOf ?? throw new ArgumentNullException(nameof(keyOf));
        this.prefetchOf = prefetchOf ?? throw new ArgumentNullException(nameof(prefetchOf));
        this.promote = promote ?? throw new ArgumentNullException(nameof(promote));
        if (demandCapacity < 1 || prefetchCapacity < 0 || outstandingCapacity < 1)
            throw new ArgumentOutOfRangeException(nameof(demandCapacity));
        this.demandCapacity = demandCapacity;
        this.prefetchCapacity = prefetchCapacity;
        this.outstandingCapacity = outstandingCapacity;
    }

    public int DemandCount { get { lock (gate) return WaitingCount(false); } }
    public int PrefetchCount { get { lock (gate) return WaitingCount(true); } }
    public int OutstandingCount { get { lock (gate) return owners.Count - waiting.Count; } }
    public int Count { get { lock (gate) return owners.Count; } }
    public bool HasDemand { get { lock (gate) return HasDemandLocked(); } }
    public bool HasWaitingWork { get { lock (gate) return waiting.Count != 0; } }
    public bool HasWaitingDemand { get { lock (gate) return waiting.Exists(IsDemand); } }
    public bool Contains(string key) { lock (gate) return owners.ContainsKey(key); }
    public bool IsDemanded(string key) { lock (gate) return demanded.Contains(key); }
    public bool IsRelevant(string key) { lock (gate) return demanded.Contains(key) || forecast.Contains(key); }

    private int WaitingCount(bool prefetch)
    {
        int count = 0;
        foreach (Entry entry in waiting) if (entry.Prefetch == prefetch) count++;
        return count;
    }

    private bool HasDemandLocked()
    {
        foreach (Entry entry in owners.Values)
            if (!entry.Prefetch || demanded.Contains(entry.Ticket.Key)) return true;
        return false;
    }
    private bool IsDemand(Entry entry) => !entry.Prefetch || demanded.Contains(entry.Ticket.Key);

    private void Promote(Entry entry)
    {
        T job = promote(entry.Ticket.Job);
        if (keyOf(job) != entry.Ticket.Key || prefetchOf(job))
            throw new InvalidOperationException("Artwork promotion must preserve key and clear prefetch");
        entry.Ticket = entry.Ticket with { Job = job };
        entry.Prefetch = false;
    }

    private void RemoveWaiting(int index, ref List<Ticket>? dropped)
    {
        Entry entry = waiting[index];
        waiting.RemoveAt(index);
        owners.Remove(entry.Ticket.Key);
        (dropped ??= new List<Ticket>()).Add(entry.Ticket);
    }

    /// <summary>
    /// Replace observed interests. Only waiting jobs are removed here. Reserved
    /// jobs are checked again at dispatch; active/completed owners remain intact.
    /// Waiting demand that is no longer demanded is discarded, even if its key
    /// is forecast, rather than changing caller-owned forecast metadata.
    /// </summary>
    public Ticket[] Reconcile(IReadOnlyCollection<string> currentDemand,
        IReadOnlyCollection<string> currentForecast)
    {
        if (currentDemand == null || currentForecast == null) throw new ArgumentNullException();
        lock (gate)
        {
            demanded.Clear(); demanded.UnionWith(currentDemand);
            forecast.Clear(); forecast.UnionWith(currentForecast);
            List<Ticket>? dropped = null;
            for (int i = waiting.Count - 1; i >= 0; i--)
            {
                Entry entry = waiting[i];
                bool keep = demanded.Contains(entry.Ticket.Key) ||
                    entry.Prefetch && forecast.Contains(entry.Ticket.Key);
                if (!keep) RemoveWaiting(i, ref dropped);
            }
            int demandCount = WaitingCount(false);
            for (int i = 0; i < waiting.Count;)
            {
                Entry entry = waiting[i];
                if (entry.Prefetch && demanded.Contains(entry.Ticket.Key))
                {
                    if (demandCount == demandCapacity) { RemoveWaiting(i, ref dropped); continue; }
                    Promote(entry); demandCount++;
                }
                i++;
            }
            return dropped?.ToArray() ?? Array.Empty<Ticket>();
        }
    }

    /// <summary>
    /// Register freshly observed interest, then enqueue or deduplicate. Returns
    /// true for an existing owner too; false means no owner was acquired. A full
    /// Reconcile later replaces these provisional interests. Selectors are pure.
    /// </summary>
    public bool TryEnqueue(T job, out Ticket ticket)
    {
        string key = keyOf(job);
        if (string.IsNullOrEmpty(key)) throw new ArgumentException("Artwork key is required");
        bool prefetch = prefetchOf(job);
        lock (gate)
        {
            (prefetch ? forecast : demanded).Add(key);
            if (owners.TryGetValue(key, out Entry? existing))
            {
                if (!prefetch && existing.State == State.Waiting && existing.Prefetch &&
                    WaitingCount(false) < demandCapacity) Promote(existing);
                ticket = existing.Ticket;
                return true;
            }
            ticket = default;
            if (prefetch ? WaitingCount(true) >= prefetchCapacity || HasDemandLocked()
                         : WaitingCount(false) >= demandCapacity) return false;
            ticket = new Ticket(checked(++lastId), key, job);
            var entry = new Entry { Ticket = ticket, State = State.Waiting, Prefetch = prefetch };
            owners.Add(key, entry);
            waiting.Add(entry);
            return true;
        }
    }

    /// <summary>
    /// Reserve a compatible demand-first batch. Await glyph-idle before calling;
    /// no inference starts here. Outstanding reservations, active jobs and unread
    /// completed results together are bounded. Acknowledge must wake the caller's
    /// scheduler when it frees capacity.
    /// </summary>
    public Ticket[] Take(Func<T, T, bool> compatible, int maxBatch = 4, bool allowPrefetch = true)
    {
        if (compatible == null) throw new ArgumentNullException(nameof(compatible));
        if (maxBatch < 1) throw new ArgumentOutOfRangeException(nameof(maxBatch));
        lock (gate)
        {
            int room = Math.Min(maxBatch, outstandingCapacity - (owners.Count - waiting.Count));
            if (room <= 0 || waiting.Count == 0) return Array.Empty<Ticket>();
            Entry? first = waiting.Find(IsDemand);
            if (first == null && !allowPrefetch) return Array.Empty<Ticket>();
            first ??= waiting[0];
            var batch = new List<Ticket>(room);
            if (first.Prefetch && demanded.Contains(first.Ticket.Key)) Promote(first);
            waiting.Remove(first); first.State = State.Reserved; batch.Add(first.Ticket);
            for (int i = 0; i < waiting.Count && batch.Count < room;)
            {
                Entry next = waiting[i];
                if (next.Prefetch == first.Prefetch && compatible(first.Ticket.Job, next.Ticket.Job))
                {
                    waiting.RemoveAt(i); next.State = State.Reserved; batch.Add(next.Ticket);
                }
                else i++;
            }
            return batch.ToArray();
        }
    }

    /// <summary>
    /// Call after input preparation and another glyph-idle wait, immediately
    /// before sending inference. Drops only obsolete reservations and returns
    /// surviving tickets with up-to-date promotion metadata. The returned batch
    /// may be smaller; rebuild its request from these tickets. After this commit
    /// the jobs are active and cannot be pruned by a newer scene.
    /// </summary>
    public Ticket[] RecheckDispatch(IReadOnlyList<Ticket> batch, bool allowPrefetch = true)
    {
        if (batch == null) throw new ArgumentNullException(nameof(batch));
        lock (gate)
        {
            var result = new List<Ticket>(batch.Count);
            foreach (Ticket ticket in batch)
            {
                if (!owners.TryGetValue(ticket.Key, out Entry? entry) ||
                    entry.Ticket.Id != ticket.Id || entry.State != State.Reserved) continue;
                bool nowDemanded = demanded.Contains(ticket.Key);
                if (!nowDemanded && !(entry.Prefetch && forecast.Contains(ticket.Key)))
                { owners.Remove(ticket.Key); continue; }
                // Speculation selected before an input/glyph wait must not jump
                // ahead of newly arrived demand. It has not been dispatched.
                if (!nowDemanded && entry.Prefetch && (!allowPrefetch || waiting.Exists(IsDemand)))
                {
                    if (WaitingCount(true) < prefetchCapacity)
                    {
                        // A later reservation must not accept a completion from
                        // the abandoned reservation, even for this same job.
                        entry.Ticket = entry.Ticket with { Id = checked(++lastId) };
                        entry.State = State.Waiting; waiting.Add(entry);
                    }
                    else owners.Remove(ticket.Key);
                    continue;
                }
                if (nowDemanded && entry.Prefetch) Promote(entry);
                entry.State = State.Active;
                result.Add(entry.Ticket);
            }
            return result.ToArray();
        }
    }

    /// <summary>
    /// Retain a consumed wake while text temporarily prevents a reservation.
    /// A flag change after the wait must not strand queued work waiting for a
    /// second semaphore signal. Capacity exhaustion instead awaits caller ack.
    /// </summary>
    public async Task<Ticket[]> ReserveWhenReadyAsync(Func<T, T, bool> compatible,
        Func<bool> foregroundPending, Func<bool> speculativePending,
        CancellationToken token, int maxBatch = 4)
    {
        while (HasWaitingWork)
        {
            await EnhancedArtworkTextGate.WaitAsync(foregroundPending, speculativePending,
                () => HasWaitingDemand || !HasWaitingWork, token).ConfigureAwait(false);
            var batch = Take(compatible, maxBatch, allowPrefetch: !speculativePending());
            if (batch.Length != 0) return batch;
            if (!HasWaitingWork || OutstandingCount >= outstandingCapacity) return Array.Empty<Ticket>();
            await Task.Delay(4, token).ConfigureAwait(false);
        }
        token.ThrowIfCancellationRequested();
        return Array.Empty<Ticket>();
    }

    /// <summary>Retain the exact key owner while its result waits for the UI.</summary>
    public bool Complete(Ticket ticket)
    {
        lock (gate)
        {
            if (!owners.TryGetValue(ticket.Key, out Entry? entry) || entry.Ticket.Id != ticket.Id ||
                entry.State != State.Active) return false;
            entry.State = State.Completed;
            return true;
        }
    }

    /// <summary>A stale result must never clear a later owner of the same key.</summary>
    public bool Acknowledge(long id, string key)
    {
        lock (gate)
        {
            if (!owners.TryGetValue(key, out Entry? entry) || entry.Ticket.Id != id ||
                entry.State != State.Completed) return false;
            return owners.Remove(key);
        }
    }
}

/// <summary>Worker-safe flags/callbacks only; never reads scene or glyph collections.</summary>
public static class EnhancedArtworkTextGate
{
    public static async Task WaitAsync(Func<bool> foregroundPending,
        Func<bool> speculativePending, Func<bool> demandPending, CancellationToken token)
    {
        if (foregroundPending == null || speculativePending == null || demandPending == null)
            throw new ArgumentNullException();
        while (foregroundPending() || speculativePending() && !demandPending())
            await Task.Delay(4, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
    }
}
