// SPDX-License-Identifier: MIT
// Isolated redraw of an immutable observed mining frame. No engine, script,
// animations, weather, input, save, or audio owner is cloned or executed.
using Godot;
using System;
using System.IO;
using System.Threading.Tasks;

public static class EnhancedMiningScene
{
    /// <summary>Redraw a retained historical frame in an isolated viewport.
    /// This is an exact observed-frame reconstruction, not a claimed replay of
    /// an unrecorded old scene. Source PNG remains the authoritative media.</summary>
    public static async Task<byte[]> RenderAsync(Node owner, EnhancedMiningContext.Snapshot snapshot)
    {
        if (!GodotObject.IsInstanceValid(owner) || !owner.IsInsideTree() || snapshot?.ScreenshotAvailable != true)
            throw new InvalidOperationException("mining_retained_scene_unavailable");
        byte[] png = snapshot.ScreenshotPng;
        if (png == null || png.Length > EnhancedMiningContext.ScreenshotByteCap)
            throw new InvalidDataException("mining_retained_scene_extent");
        using var image = new Image();
        if (image.LoadPngFromBuffer(png) != Error.Ok || image.GetWidth() != 1280 || image.GetHeight() != 720)
            throw new InvalidDataException("mining_retained_scene_format");
        using var texture = ImageTexture.CreateFromImage(image);
        var viewport = new SubViewport { Name = "MiningRetainedScene", Size = new Vector2I(1280, 720),
            TransparentBg = false, HandleInputLocally = false, Disable3D = true,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Once };
        var view = new TextureRect { Texture = texture, Position = Vector2.Zero, Size = new Vector2(1280, 720),
            MouseFilter = Control.MouseFilterEnum.Ignore, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale, TextureFilter = CanvasItem.TextureFilterEnum.Nearest };
        viewport.AddChild(view);
        owner.AddChild(viewport);
        try
        {
            // Await a natural render only. ForceDraw and input injection are
            // intentionally absent; the live engine can continue normally.
            await owner.ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            if (!GodotObject.IsInstanceValid(viewport) || !viewport.IsInsideTree())
                throw new InvalidOperationException("mining_retained_scene_closed");
            using Image result = viewport.GetTexture().GetImage();
            byte[] rendered = result.SavePngToBuffer();
            if (rendered.Length == 0 || rendered.Length > EnhancedMiningContext.ScreenshotByteCap)
                throw new InvalidDataException("mining_retained_scene_output");
            return rendered;
        }
        finally { if (GodotObject.IsInstanceValid(viewport)) viewport.QueueFree(); }
    }
}
