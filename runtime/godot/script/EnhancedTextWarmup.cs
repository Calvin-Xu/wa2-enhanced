// SPDX-License-Identifier: MIT
// Text preparation is scheduled ahead of neural artwork, never from _Draw.
using Godot;
using System;
using System.Collections.Generic;

public partial class EnhancedTextWarmup : Node
{
    private Wa2Script owner;
    private CoreScriptFormat format;
    private uint cursor;
    private Vector2I scale;
    private bool scanned;
    private readonly Queue<EnhancedTextForecast.Candidate> upcoming = new();
    public override void _Ready() => ProcessPriority = 900; // Story updates, text, artwork (1000), draw.

    public override void _Process(double delta)
    {
        // Visible UI glyphs need the pump even at title/menus with no script.
        EnhancedVectorText.ProcessPending();
        Forecast();
    }

    private void Reset()
    {
        if (owner != null) EnhancedVectorText.DiscardSpeculativeWork();
        owner = null; format = null; scanned = false; upcoming.Clear();
    }
    private void Forecast()
    {
        var engine = Wa2EngineMain.Engine;
        var script = engine?.Script;
        var label = engine?.AdvMain?.TextLabel;
        if (!EnhancedVectorText.Enabled || !GodotObject.IsInstanceValid(engine) || !engine.IsInsideTree() ||
            engine.State != Wa2EngineMain.GameState.GAME || engine.Lang != Wa2EngineMain.Language.JP ||
            script?.Format == null || !ReferenceEquals(script._engine, engine) ||
            engine.ScriptStack.Count == 0 || !ReferenceEquals(engine.ScriptStack.Peek(), script) ||
            !GodotObject.IsInstanceValid(label) || !label.IsInsideTree())
        { Reset(); return; }
        Transform2D transform = EnhancedVectorText.LabelRasterTransform(label);
        Vector2 size = new(transform.X.Length(), transform.Y.Length());
        if (!size.IsFinite()) { Reset(); return; }
        var nextScale = new Vector2I((int)MathF.Round(size.X * 64), (int)MathF.Round(size.Y * 64));
        if (!scanned || !ReferenceEquals(owner, script) || !ReferenceEquals(format, script.Format) ||
            cursor != script.ScriptPos || scale != nextScale)
        {
            if (!ReferenceEquals(owner, script) || !ReferenceEquals(format, script.Format) ||
                script.ScriptPos < cursor || scale != nextScale)
                EnhancedVectorText.DiscardSpeculativeWork();
            owner = script; format = script.Format; cursor = script.ScriptPos; scale = nextScale;
            upcoming.Clear(); scanned = true;
            try
            {
                foreach (var candidate in script.TextForecast.Scan(cursor).Candidates) upcoming.Enqueue(candidate);
            }
            catch (Exception error) when (error is System.IO.InvalidDataException or ArgumentException or OverflowException)
            {
                // Optional read-ahead cannot stop the story. Retry only when
                // owner/cursor/scale changes; no resource names or text logged.
                upcoming.Clear();
            }
        }
        // Bound per-frame submissions as well as the physical look-ahead window.
        // Cache-only preparation is safe across a branch/rewind. Visible glyph
        // requests and the raster backend's own queue bound retain precedence.
        if (upcoming.TryDequeue(out var next)) EnhancedVectorText.PrewarmSource(next.Source, label);
    }

    public override void _ExitTree()
    {
        Reset();
        EnhancedVectorText.Shutdown();
    }
}
