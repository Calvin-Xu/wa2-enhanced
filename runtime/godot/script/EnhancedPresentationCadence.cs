// SPDX-License-Identifier: MIT
// Source candidate: transient Enhanced presentation timing, not saved VM state.
using System;

public sealed class EnhancedPresentationCadence
{
    public const int LogicalRate = 60;
    public const int MaximumUpdates = 6;
    public const int MaximumCatchupMilliseconds = 100;

    public readonly record struct Result(int Updates, int Calls, long DroppedDeadlines,
        bool Reset, bool ResetDuringCallback);

    private long anchor;
    private long lastSample;
    private long nextTick;
    private ulong epoch;
    private bool initialized;
    private bool advancing;

    // Reset only this transient phase. The caller owns all saved scheduler cells.
    // There is no immediate update: the first deadline is anchor + 16 ms.
    public void Reset(long sampleMilliseconds)
    {
        anchor = lastSample = sampleMilliseconds;
        nextTick = 1;
        initialized = true;
        epoch = unchecked(epoch + 1);
    }

    // update(canonicalMilliseconds, remainingActualUpdateBudget) returns the
    // number of actual logical updates, including any legacy scheduler catchup.
    public Result Advance(long sampleMilliseconds, Func<long, int, int> update)
    {
        ArgumentNullException.ThrowIfNull(update);
        if (advancing) throw new InvalidOperationException("Reentrant presentation advance");
        if (!initialized)
        {
            Reset(sampleMilliseconds);
            return new(0, 0, 0, true, false);
        }

        long elapsed;
        long gap;
        try
        {
            elapsed = checked(sampleMilliseconds - anchor);
            gap = checked(sampleMilliseconds - lastSample);
        }
        catch (OverflowException)
        {
            Reset(sampleMilliseconds);
            return new(0, 0, 0, true, false);
        }
        // This also handles a signed 32-bit gameplay-clock wrap without changing
        // any of the original scheduler's raw signed cells.
        if (gap < 0 || elapsed < 0 || elapsed > (long.MaxValue - 59) / LogicalRate)
        {
            Reset(sampleMilliseconds);
            return new(0, 0, 0, true, false);
        }
        lastSample = sampleMilliseconds;

        // Inverse of floor(n * 1000 / 60), including the deadline at 16 ms.
        long lastDueTick = (elapsed * LogicalRate + 59) / 1000;
        if (lastDueTick < nextTick) return new(0, 0, 0, false, false);
        long due = lastDueTick - nextTick + 1;
        long dropped = 0;
        if (gap > MaximumCatchupMilliseconds || due > MaximumUpdates)
        {
            // Coalesce stale presentation deadlines. The unchanged legacy
            // scheduler alone decides how its saved/clamped catchup behaves.
            dropped = due - 1;
            nextTick = lastDueTick;
        }

        int updates = 0;
        int calls = 0;
        ulong enteredEpoch = epoch;
        advancing = true;
        try
        {
            while (nextTick <= lastDueTick && updates < MaximumUpdates)
            {
                long offset = checked((nextTick / LogicalRate) * 1000 +
                    (nextTick % LogicalRate) * 1000 / LogicalRate);
                long timestamp = checked(anchor + offset);
                int remaining = MaximumUpdates - updates;
                int actual = update(timestamp, remaining);
                if (actual < 0 || actual > remaining)
                    throw new InvalidOperationException("Presentation callback exceeded its actual update budget");
                updates += actual;
                calls++;
                // A Load/reset/scene transition may occur inside the callback.
                // Never consume any deadline belonging to that new epoch.
                if (epoch != enteredEpoch)
                    return new(updates, calls, dropped, false, true);

                // One failed gate consumes one offered deadline. A legacy
                // multi-update consumes overlapping *already due* deadlines,
                // but never steals future ticks to repay previously saved debt.
                long consumed = Math.Min(lastDueTick - nextTick + 1, Math.Max(1, actual));
                nextTick += consumed;
            }
            return new(updates, calls, dropped, false, false);
        }
        finally { advancing = false; }
    }
}
