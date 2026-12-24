// SPDX-License-Identifier: MIT
// Main-thread UI artwork interest. Canvas draw commands persist between redraws;
// keep the last drawn crops while their weak owner is visible, not for a TTL.
using Godot;
using System;
using System.Collections.Generic;

public sealed class EnhancedArtworkInterest : IDisposable
{
    public readonly record struct Request(ulong TextureIdentity, Rect2I Region);
    private const int OwnerLimit = 4096, PerOwnerLimit = 128, RequestLimit = 8192;
    private sealed class Owner
    {
        public readonly ulong Identity;
        public readonly WeakReference<CanvasItem> Item;
        public readonly Dictionary<Request, long> Observed = new();
        public readonly Dictionary<Request, long> Current = new();
        public long LastRedrawnFrame = -1;
        public Action DrawHandler;
        public Owner(CanvasItem item)
        { Identity = item.GetInstanceId(); Item = new(item); }
    }
    private readonly Dictionary<ulong, Owner> owners = new();
    private readonly List<ulong> retiredOwners = new();
    private readonly List<Request> retiredRequests = new();
    private long frame;
    private int requestCount;
    private bool disposed;
    public int OwnerCount => owners.Count;
    public int RequestCount => requestCount;

    // Call at the start of the host's artwork frame, before owner discovery.
    // Observations and Draw notifications use this same clock regardless of
    // whether native notification drawing or managed signal drawing ran first.
    public void BeginFrame(long currentFrame) => frame = currentFrame;

    public void Track(CanvasItem item)
    {
        if (disposed || !Live(item) || !item.IsInsideTree()) return;
        Rid canvas = item.GetCanvasItem();
        if (!canvas.IsValid) return;
        ulong canvasId = canvas.Id, identity = item.GetInstanceId();
        if (owners.TryGetValue(canvasId, out var existing))
        {
            if (existing.Identity == identity && existing.Item.TryGetTarget(out var prior) && Live(prior)) return;
            RemoveOwner(canvasId);
        }
        if (owners.Count >= OwnerLimit)
        {
            PruneDeadOwners();
            if (owners.Count >= OwnerLimit) return;
        }
        var state = new Owner(item);
        // Do not clear here. Godot emits Draw after native NOTIFICATION_DRAW,
        // and an earlier signal handler may already have recorded this redraw.
        // The next collection retires only requests older than this redraw.
        state.DrawHandler = () => state.LastRedrawnFrame = frame;
        item.Draw += state.DrawHandler;
        owners.Add(canvasId, state);
    }

    // The host supplies its policy-qualified canonical cell or whole-image
    // region. Neither asset bytes nor strong Texture2D references live here.
    public bool Observe(Rid canvas, ulong textureIdentity, Rect2I canonicalRegion)
        => Record(canvas, textureIdentity, canonicalRegion, false);

    // Native style/whole-image bindings are inspected during _Process rather
    // than through a draw callback. Refresh these before CollectActive each
    // frame; a Draw notification must not retire this separate interest set.
    public bool ObserveCurrent(Rid canvas, ulong textureIdentity, Rect2I canonicalRegion)
        => Record(canvas, textureIdentity, canonicalRegion, true);

    private bool Record(Rid canvas, ulong textureIdentity, Rect2I canonicalRegion, bool current)
    {
        if (disposed || !canvas.IsValid || textureIdentity == 0 ||
            canonicalRegion.Position.X < 0 || canonicalRegion.Position.Y < 0 ||
            canonicalRegion.Size.X <= 0 || canonicalRegion.Size.Y <= 0 ||
            !owners.TryGetValue(canvas.Id, out var state)) return false;
        // A freed canvas RID can be reused before periodic owner collection.
        // Never attach that new canvas's request to an old weak owner.
        if (!state.Item.TryGetTarget(out var item) || !Live(item) || !item.IsInsideTree() ||
            item.GetInstanceId() != state.Identity || item.GetCanvasItem() != canvas) return false;
        var request = new Request(textureIdentity, canonicalRegion);
        var observations = current ? state.Current : state.Observed;
        if (!observations.ContainsKey(request))
        {
            if (state.Observed.Count + state.Current.Count >= PerOwnerLimit || requestCount >= RequestLimit) return false;
            requestCount++;
        }
        observations[request] = frame;
        return true;
    }

    // Reuse the caller's set. Hidden owners retain their bounded draw metadata
    // but do not keep jobs alive. A redraw with no artwork retires old requests;
    // an unchanged visible static owner needs no redraw or time-based refresh.
    public void CollectActive(HashSet<Request> target)
    {
        target.Clear();
        if (disposed) return;
        retiredOwners.Clear();
        foreach (var pair in owners)
        {
            var state = pair.Value;
            if (!state.Item.TryGetTarget(out var item) || !Live(item) || !item.IsInsideTree())
            { retiredOwners.Add(pair.Key); continue; }
            retiredRequests.Clear();
            bool visible = item.IsVisibleInTree();
            foreach (var request in state.Observed)
            {
                if (request.Value < state.LastRedrawnFrame) retiredRequests.Add(request.Key);
                else if (visible) target.Add(request.Key);
            }
            foreach (var request in retiredRequests)
                if (state.Observed.Remove(request)) requestCount--;
            retiredRequests.Clear();
            foreach (var request in state.Current)
            {
                if (request.Value != frame) retiredRequests.Add(request.Key);
                else if (visible) target.Add(request.Key);
            }
            foreach (var request in retiredRequests)
                if (state.Current.Remove(request)) requestCount--;
        }
        foreach (ulong key in retiredOwners) RemoveOwner(key);
        retiredOwners.Clear(); retiredRequests.Clear();
    }

    private void PruneDeadOwners()
    {
        retiredOwners.Clear();
        foreach (var pair in owners)
            if (!pair.Value.Item.TryGetTarget(out var item) || !Live(item) || !item.IsInsideTree())
                retiredOwners.Add(pair.Key);
        foreach (ulong key in retiredOwners) RemoveOwner(key);
        retiredOwners.Clear();
    }
    private void RemoveOwner(ulong key)
    {
        if (!owners.Remove(key, out var state)) return;
        requestCount -= state.Observed.Count + state.Current.Count;
        if (state.Item.TryGetTarget(out var item) && Live(item)) item.Draw -= state.DrawHandler;
        state.Observed.Clear(); state.Current.Clear();
    }
    private static bool Live(GodotObject item) => item != null && GodotObject.IsInstanceValid(item);

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        foreach (var state in owners.Values)
            if (state.Item.TryGetTarget(out var item) && Live(item)) item.Draw -= state.DrawHandler;
        owners.Clear(); retiredOwners.Clear(); retiredRequests.Clear(); requestCount = 0;
    }
}
