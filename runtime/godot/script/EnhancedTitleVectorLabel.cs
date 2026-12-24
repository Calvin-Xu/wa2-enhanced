// SPDX-License-Identifier: MIT
// Primary title labels use measured Seurat DB sizes, glyph origins and ruby
// runs. Original buttons, atlas effects, input and fades remain owners.
using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

public partial class EnhancedTitleVectorLabel : Node
{
    private sealed record Run(string Text, float Size, float Baseline, float[] X, float Stroke = 0, bool Medium = false,
        int PaletteTop = 0, int PaletteBottom = 39, byte[] NormalPaletteRgb = null, byte[] SelectedPaletteRgb = null,
        float ScaleX = 1);
    private sealed record Layout(bool Special, int Row, Run[] Runs)
    {
        public Layout(bool special, int row, string text, float[] x) : this(special, row,
            new[] { new Run(text, 24, special ? 23.0625f : 23, x, special ? .0625f : 0) }) { }
        public int Width => Special ? 400 : 320;
        public string Text => string.Join("", Array.ConvertAll(Runs, run => run.Text));
    }
    // Clean font outlines with measured size, placement and small raster
    // weight corrections. No bitmap tracing or per-glyph outline distortion.
    private static readonly Layout[] Layouts = {
        new(false, 0, new[] { new Run("はじめから", 24f, 23f, new float[] { 96.0625f, 121.625f, 148.5f, 174.5f, 200.0625f }, 0f) }),
        new(false, 1, new[] { new Run("つづきから", 24f, 23f, new float[] { 95.9375f, 121.75f, 148.25f, 174.5f, 200.0625f }, 0f) }),
        new(false, 2, new[] { new Run("オプション", 24f, 23f, new float[] { 98.0625f, 124.25f, 149f, 172.625f, 198f }, 0f) }),
        new(false, 3, new[] { new Run("スペシャル", 24f, 23f, new float[] { 98f, 124f, 150f, 172.75f, 197.5f }, 0f) }),
        new(false, 4, new[] { new Run("ゲーム終了", 24f, 23f, new float[] { 97.5625f, 123f, 146f, 172.375f, 198.4375f }, 0f) }),
        new(false, 5, new[] { new Run("-introductory chapter-", 24f, 23f, new float[] { 13f, 24.625f, 30.75f, 47.5625f, 57.375f, 67.3125f, 84.9375f, 101.625f, 118f, 133.8125f, 143.3125f, 161.375f, 171f, 185f, 194f, 209.75f, 226.4375f, 242.4375f, 259.5625f, 269f, 285.625f, 296f }, 0.125f) }),
        new(false, 6, new[] { new Run("-closing chapter-", 24f, 22.9375f, new float[] { 46f, 57.25f, 73.625f, 80.3125f, 97.6875f, 112.625f, 118.75f, 135.5f, 151.875f, 160.25f, 176.75f, 193.0625f, 208.8125f, 225.8125f, 236f, 252.625f, 263f }, 0.125f) }),
        new(false, 7, new[] { new Run("-coda-", 24f, 23f, new float[] { 116f, 127f, 143.0625f, 160.1875f, 177.4375f, 193f }, 0.125f) }),
        new(false, 8, new[] { new Run("戻る", 24f, 23f, new float[] { 130.4375f, 165.5f }, 0f) }),
        new(false, 9, new[] { new Run("デジタルノベル", 23.875f, 22.9375f, new float[] { 74.4375f, 100.125f, 125.3125f, 149.5625f, 173.0625f, 195.125f, 221.5625f }, 0f) }),
        new(false, 10, new[] { new Run("CGモード", 24f, 22.875f, new float[] { 102.9375f, 123.875f, 146.0625f, 171f, 192.8125f }, 0f) }),
        new(false, 11, new[] { new Run("シーンリプレイ", 23.875f, 22.9375f, new float[] { 73.0625f, 98.0625f, 123.0625f, 147.375f, 173.3125f, 198.1875f, 223.75f }, 0f) }),
        new(false, 12, new[] { new Run("音楽モード", 24f, 22.9375f, new float[] { 98.4375f, 124.4375f, 150.0625f, 175f, 197.3125f }, 0f) }),
        new(false, 13, new[] { new Run("ボイスメッセージ", 23.75f, 22.8125f, new float[] { 61.875f, 87.8125f, 112.1875f, 136.125f, 159.375f, 183.75f, 209.125f, 234.25f }, 0f) }),
        new(false, 14, new[] { new Run("雪が解け、そして雪が降るまで", 24f, 22.9375f, new float[] { 13.625f, 35.8125f, 58.1875f, 80.3125f, 101f, 112.6875f, 133.375f, 154.4375f, 177.1875f, 198.9375f, 221.3125f, 242.9375f, 264.75f, 284.4375f }, 0f, ScaleX: .9f) }),
        new(false, 15, new[] { new Run("歌を忘れた偶像", 24f, 23f, new float[] { 70.5f, 96.5f, 121.9375f, 147.9375f, 174.25f, 199.625f, 225.625f }, 0f, PaletteTop: 0, PaletteBottom: 25), new Run("アイドル", 8.4375f, 37.125f, new float[] { 206.375f, 215.9375f, 224.625f, 235.8125f }, 0.0625f, PaletteTop: 31, PaletteBottom: 36, NormalPaletteRgb: new byte[] { 255, 255, 255 }, SelectedPaletteRgb: new byte[] { 255, 247, 153 }) }),
        new(true, 0, new[] { new Run("ミニアフターストーリー", 24f, 23.0625f, new float[] { 69.1875f, 93.75f, 119.4375f, 144.5625f, 170.1875f, 194.375f, 216.625f, 237.1875f, 261.625f, 284.3125f, 306.625f }, 0.0625f) }),
        new(true, 1, new[] { new Run("デジタルノベル", 24f, 23.0625f, new float[] { 113.875f, 140.1875f, 165.6875f, 189.5625f, 212.625f, 235.5625f, 262.0625f }, 0.0625f) }),
        new(true, 2, new[] { new Run("ボイスドラマ", 24f, 23.0625f, new float[] { 125.25f, 152.3125f, 175.625f, 198.3125f, 225f, 251.1875f }, 0.0625f) }),
        new(true, 3, new[] { new Run("エクストラエピソード", 24f, 23.0625f, new float[] { 76.3125f, 102.5625f, 126.625f, 149.75f, 175f, 200.75f, 226.6875f, 252.625f, 277.625f, 299.3125f }, 0.0625f) }),
        new(true, 4, new[] { new Run("幸せへと戻る道", 24f, 23f, new float[] { 111.75f, 138f, 163.3125f, 189.9375f, 215.125f, 239.8125f, 264.1875f }, 0.0625f) }),
        new(true, 5, new[] { new Run("幸せへと進む道", 24f, 23f, new float[] { 110.75f, 137.5f, 163.0625f, 188.9375f, 214.25f, 239.5f, 265.1875f }, 0.0625f) }),
        new(true, 6, new[] { new Run("『彼の神様、あいつの救世主』", 24f, 23.0625f, new float[] { 24.8125f, 51f, 77.5f, 104.0625f, 130.75f, 155.75f, 167.5625f, 193.1875f, 218.9375f, 245.5f, 271.875f, 298.625f, 325.375f, 350.9375f }, 0.0625f) }),
        new(true, 7, new[] { new Run("『雪が解け、そして雪が降るまで』", 24f, 23f, new float[] { 4.8125f, 31.4375f, 58.0625f, 84.5f, 110.8125f, 133.75f, 142.9375f, 166.375f, 189.9375f, 216.4375f, 243.0625f, 269.5f, 294.8125f, 320.5625f, 344.4375f, 370.9375f }, 0.0625f) }),
        new(true, 8, new[] { new Run("『祭りの後～雪菜の三十分～』", 24f, 23f, new float[] { 17.8125f, 44.1875f, 69f, 93.875f, 120.6875f, 147.4375f, 173.4375f, 199.9375f, 225.875f, 252.5f, 278.625f, 305.625f, 332.4375f, 357.9375f }, 0.0625f) }),
        new(true, 9, new[] { new Run("『Twinkle Snow～夢想～』", 24f, 23f, new float[] { 20.8125f, 47.625f, 64.8125f, 87.375f, 95.5f, 113.75f, 130.5625f, 138.9375f, 158.5625f, 165.3125f, 185.5f, 203.3125f, 222.5625f, 249.5f, 275.5f, 302.0625f, 328.5f, 354.9375f }, 0.125f) }),
        new(true, 10, new[] { new Run("『歌を忘れた偶像』", 24.125f, 23.0625f, new float[] { 82.25f, 108.9375f, 134.875f, 161.5f, 187.875f, 214.4375f, 240.9375f, 266.875f, 293.4375f }, 0.0625f, PaletteTop: 0, PaletteBottom: 25), new Run("アイドル", 9.25f, 35.1875f, new float[] { 247.1875f, 257.75f, 267f, 277.6875f }, 0.1875f, PaletteTop: 27, PaletteBottom: 35, NormalPaletteRgb: new byte[] { 255, 255, 255, 253, 254, 255, 241, 246, 250, 228, 236, 245, 214, 225, 239, 198, 214, 233, 181, 201, 227, 165, 190, 221, 150, 178, 215 }, SelectedPaletteRgb: new byte[] { 255, 248, 153, 255, 248, 153, 255, 245, 151, 254, 236, 141, 252, 223, 127, 251, 209, 112, 250, 196, 98, 248, 186, 86, 248, 181, 81 }) }),
        new(true, 11, new[] { new Run("『雪菜姫の受難と大臣の悪巧み』", 24f, 23f, new float[] { 2.8125f, 29.4375f, 55.9375f, 82.25f, 108.875f, 135f, 161.375f, 187.9375f, 214.3125f, 241f, 266.875f, 293.5625f, 319.9375f, 346.25f, 372.9375f }, 0.0625f) }),
        new(true, 12, new[] { new Run("『台風一過の小春日和』", 24f, 22.9375f, new float[] { 56.375f, 82.5f, 109.125f, 135.4375f, 162.125f, 188.5625f, 214.4375f, 241f, 267.5f, 293.5625f, 319.4375f }, 0.0625f) }),
        new(true, 13, new[] { new Run("『もう、ホワイトアルバムの季節じゃない』", 24f, 23f, new float[] { 2.5f, 22.875f, 41.9375f, 61.875f, 72.25f, 92.625f, 114.1875f, 131.5625f, 151.1875f, 170.9375f, 192.1875f, 213.8125f, 235.3125f, 256.8125f, 277.75f, 297.0625f, 316.0625f, 336.625f, 356.9375f, 377.125f }, 0.0625f, ScaleX: .85f) }),
        new(true, 14, new[] { new Run("『祭りの前～ふたりの二十四時間～』", 23.9375f, 23f, new float[] { 0.875f, 25.1875f, 47.6875f, 70.3125f, 94.0625f, 118.0625f, 141.75f, 166.3125f, 187.6875f, 210.3125f, 234.25f, 257.5f, 281.5625f, 306.0625f, 329.9375f, 353.9375f, 375.1875f }, 0.0625f) }),
        new(true, 15, new[] { new Run("『祭りの日～舞台の下の物語～』", 24f, 23f, new float[] { 13.8125f, 39.6875f, 63f, 86.875f, 112f, 137.5f, 162.375f, 188f, 212.875f, 237.0625f, 261.875f, 287.625f, 312.5f, 338.4375f, 361.9375f }, 0.0625f) }),
        new(true, 16, new[] { new Run("『一泊二日の凱旋』", 24f, 22.9375f, new float[] { 83.375f, 109.4375f, 135.875f, 162.375f, 187f, 211.9375f, 238.4375f, 265.125f, 292.4375f }, 0.0625f) }),
        new(true, 17, new[] { new Run("『再会と贖罪のニューイヤー』", 24f, 23f, new float[] { 28.8125f, 54.6875f, 79.1875f, 104.4375f, 129.9375f, 154.875f, 180.5f, 205.25f, 229f, 250.625f, 276.375f, 300.0625f, 323.625f, 346.9375f }, 0.0625f) }),
        new(true, 18, new[] { new Run("『2016年の大晦日』", 24.625f, 23.25f, new float[] { 76.9375f, 103.5f, 121.375f, 137.5625f, 151.375f, 169.25f, 195.5625f, 222f, 248.8125f, 273.625f, 298.25f }, 0.0625f) }),
        new(true, 19, new[] { new Run("『幸せの日～ベッドの上の物語～』", 24f, 23f, new float[] { 8.8125f, 33.75f, 58.0625f, 82.625f, 107.125f, 131.875f, 156.1875f, 178.25f, 197.125f, 222.25f, 246.5625f, 271.25f, 295.5625f, 320.125f, 344.875f, 367.1875f }, 0.0625f) }),
        new(true, 20, new[] { new Run("不倶戴天の君へ", 24.125f, 23.0625f, new float[] { 108.5625f, 134.8125f, 161.4375f, 187.6875f, 213.4375f, 240.375f, 267.25f }, 0.0625f) }),
        new(true, 21, new[] { new Run("つづきから", 24f, 23.0625f, new float[] { 134.9375f, 161.75f, 188.25f, 214f, 240.8125f }, 0.0625f) }),
        new(true, 22, new[] { new Run("オプション", 24f, 23.0625f, new float[] { 138.0625f, 165.125f, 191.75f, 214.6875f, 238.625f }, 0.0625f) }),
        new(true, 23, new[] { new Run("戻る", 24f, 23f, new float[] { 174.125f, 201.8125f }, 0.0625f) }),
        new(true, 24, new[] { new Run("終了", 24f, 23.0625f, new float[] { 174f, 202.0625f }, 0.0625f) }),
        new(true, 25, new[] { new Run("『届かない恋、届いた』", 24f, 22.9375f, new float[] { 63.375f, 90f, 116.5f, 142.875f, 167.6875f, 194.5625f, 219.6875f, 234f, 259.6875f, 286f, 312.4375f }, 0.0625f) }),
    };
    private sealed record Palette(byte[] Pixels, float Opacity);
    private sealed record Palettes(Palette Normal, Palette Selected);
    private readonly record struct PaletteKey(int Row, int Top, int Bottom, byte Opacity);
    private sealed class PaletteSource
    {
        public readonly byte[] Pixels;
        public readonly Dictionary<PaletteKey, Palettes> Palettes = new();
        public PaletteSource(byte[] pixels) { Pixels = pixels; }
    }
    private static readonly ConditionalWeakTable<Texture2D, PaletteSource> SourcePalettes = new();
    private readonly record struct Key(bool Special, int Row, int Density, string Paint);
    private readonly record struct GlyphKey(int Codepoint, int Size, bool Medium);
    private sealed record Glyph(int Width, int Height, int X, int Y, byte[] Alpha);
    private sealed record Pending(Key Key, Layout Layout, Palettes[] Paints);
    private sealed record ColoredPixels(int Width, int Height, byte[] Rgba);
    private sealed record Built(Key Key, int Epoch, ColoredPixels Normal, ColoredPixels Selected);
    private sealed record Cached(ImageTexture Normal, ImageTexture Selected, int Epoch, long Bytes);
    private static readonly Dictionary<Key, Cached> Cache = new();
    private static readonly Queue<Key> CacheOrder = new();
    private static readonly Dictionary<GlyphKey, Glyph> Glyphs = new();
    private static readonly HashSet<Key> Scheduled = new(), Failed = new();
    private static readonly Queue<Pending> Queue = new();
    private static readonly HashSet<EnhancedTitleVectorLabel> Consumers = new();
    private static readonly HashSet<Key> VisibleRequests = new();
    private static Task<Built> worker;
    private sealed record DiskResult(Pending Request, int Epoch, Built Value);
    private static Task<DiskResult> diskWorker;
    private static readonly HashSet<Key> DiskChecked = new();
    private static EnhancedTitleLabelStore.Context titleStore;
    private static Key workingKey;
    private static int workingEpoch;
    private static ulong lastFrame = ulong.MaxValue;
    private static int cacheEpoch = -1;
    private static long cacheBytes;
    private const int Raster = 16;
    // One prepared pair per label, shared by every window/display size. The
    // text preparation setting currently targets the 3x / 4K game canvas.
    internal const int PreparedDensity = 3;
    private const long CacheBudget = 64L << 20;
    private static ShaderMaterial premultipliedMaterial;
    private static ShaderMaterial PresentationMaterial() => premultipliedMaterial ??= new ShaderMaterial {
        Shader = new Shader { Code = @"shader_type canvas_item;
render_mode blend_premul_alpha;
varying vec4 vertex_tint;
void vertex() {
    vertex_tint = COLOR;
}
void fragment() {
    vec4 pixel = texture(TEXTURE, UV);
    COLOR = vec4(pixel.rgb * vertex_tint.rgb * vertex_tint.a, pixel.a * vertex_tint.a);
}
" }
    };
    public static int ExtractedGlyphs { get; private set; }
    public static int BuiltLabels { get; private set; }
    public static int DiskHits { get; private set; }
    public static int ComposedLabels => Volatile.Read(ref composedLabels);
    public static int DiskFailures => Volatile.Read(ref diskFailures);
    private static int composedLabels, diskFailures;
    public static int PendingLabels => Scheduled.Count;
    // Explicit startup-gate service; ordinary title scheduling remains unchanged.
    // The target tree may have processing disabled, but must remain visible
    // underneath the gate's opaque cover so its actual title consumers qualify.
    public static void PrepareVisible()
    {
        if (!EnhancedVectorText.Enabled || EnhancedVectorText.ClearingCache) { EnhancedVectorText.RefreshForegroundPending(); return; }
        foreach (var consumer in Consumers)
            if (consumer.TryGetVisibleRequest(out _)) consumer.Refresh();
        EnhancedVectorText.RefreshForegroundPending();
    }
    public static bool HasVisiblePreparation => VisiblePreparationCount != 0;
    public static int VisiblePreparationCount
    {
        get
        {
            if (!EnhancedVectorText.Enabled || EnhancedVectorText.ClearingCache) return 0;
            int count = 0;
            foreach (var consumer in Consumers)
            {
                if (!consumer.TryGetVisibleRequest(out Key key) || Failed.Contains(key)) continue;
                // Missing verified faces are a terminal original-art fallback.
                if (EnhancedVectorText.FontsInitialized && !EnhancedVectorText.TitleFaceAvailable) continue;
                if (!EnhancedVectorText.FontsInitialized || consumer.active == null ||
                    consumer.active.Epoch != cacheEpoch || !consumer.VectorActive) count++;
            }
            return count;
        }
    }
    private TextureRect original, presentation;
    private Layout layout;
    private Color originalSelf;
    private Cached active;
    private string paintIdentity;
    private int previousDensity = -1, previousEpoch = -1;
    private Palettes[] paints;
    public bool VectorActive { get; private set; }
    public string Text => layout.Text;
    public TextureRect Presentation => presentation;
    public int Density => previousDensity;

    public static void Attach(TextureRect label, bool special, int atlasRow)
    {
        Layout layout = Array.Find(Layouts, x => x.Special == special && x.Row == atlasRow);
        if (layout == null || !NativePlayerMode.Enabled || Wa2EngineMain.Engine?.Lang != Wa2EngineMain.Language.JP ||
            label.Texture is not AtlasTexture atlas) return;
        Texture2D source = EnhancedUiArtwork.Original(atlas.Atlas);
        if (!GodotObject.IsInstanceValid(source) || source.GetSize() != new Vector2(layout.Width * 2, special ? 1040 : 640)) return;
        if (!SourcePalettes.TryGetValue(source, out var paletteSource))
        {
            // Snapshot once per atlas, not once per title row. Only immutable
            // managed bytes leave this scene-thread readback.
            using Image image = source.GetImage();
            if (image == null || image.IsEmpty()) return;
            image.Convert(Image.Format.Rgba8);
            paletteSource = new PaletteSource(image.GetData()); SourcePalettes.Add(source, paletteSource);
        }
        Palettes[] paints = GetPaints(layout, paletteSource);
        if (paints == null) return;
        var renderer = new EnhancedTitleVectorLabel { Name = "VectorTitleLettering", original = label,
            layout = layout, originalSelf = label.SelfModulate, paints = paints, paintIdentity = PaintIdentity(paints) };
        renderer.presentation = new TextureRect { Name = "VectorLettering", Size = new Vector2(layout.Width, 40),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, TextureFilter = CanvasItem.TextureFilterEnum.Linear,
            MouseFilter = Control.MouseFilterEnum.Ignore, SelfModulate = renderer.originalSelf,
            Material = PresentationMaterial(), Visible = false };
        label.AddChild(renderer); label.AddChild(renderer.presentation);
        renderer.Refresh();
    }
    private static Palettes[] GetPaints(Layout layout, PaletteSource paletteSource)
    {
        var paints = new Palettes[layout.Runs.Length];
        for (int i = 0; i < paints.Length; i++)
        {
            Run run = layout.Runs[i];
            if (run.PaletteTop < 0 || run.PaletteBottom > 39 || run.PaletteTop > run.PaletteBottom) return null;
            var key = new PaletteKey(layout.Row, run.PaletteTop, run.PaletteBottom, layout.Special ? (byte)217 : (byte)255);
            if (!paletteSource.Palettes.TryGetValue(key, out var paint))
            {
                paint = new Palettes(Sample(paletteSource.Pixels, layout.Width, 0, key), Sample(paletteSource.Pixels, layout.Width, 1, key));
                paletteSource.Palettes.Add(key, paint);
            }
            // A calibrated ruby palette can exclude an overlapping main-run
            // shadow that cannot be separated by exact-alpha sampling alone.
            paint = new Palettes(run.NormalPaletteRgb == null ? paint.Normal : OverridePalette(run.NormalPaletteRgb, key),
                run.SelectedPaletteRgb == null ? paint.Selected : OverridePalette(run.SelectedPaletteRgb, key));
            if (paint.Normal == null || paint.Selected == null) return null;
            paints[i] = paint;
        }
        return paints;
    }
    // Bump when extraction, shadow or composition algorithms change. Run geometry,
    // exact palettes, fonts, rasterizer and output extent are also part of the key.
    private const string PairPolicy = "title-v1-raster16-gray-unhinted-shadow-v3-premul-area";
    private static EnhancedTitleLabelStore.Key StoreKey(Pending request, EnhancedGlyphStore.Context context)
    {
        using var bytes = new MemoryStream();
        using (var writer = new BinaryWriter(bytes, Encoding.UTF8, true))
        {
            writer.Write(PairPolicy); writer.Write(context.Rasterizer);
            writer.Write(EnhancedGlyphStore.BodyFontHash); writer.Write(EnhancedGlyphStore.RubyFontHash);
            writer.Write(Raster); writer.Write(request.Key.Special); writer.Write(request.Key.Row);
            writer.Write(request.Key.Density); writer.Write(request.Key.Paint);
            writer.Write(request.Layout.Runs.Length);
            foreach (Run run in request.Layout.Runs)
            {
                writer.Write(run.Text); writer.Write(run.Size); writer.Write(run.Baseline);
                writer.Write(run.Stroke); writer.Write(run.Medium); writer.Write(run.ScaleX);
                writer.Write(run.PaletteTop); writer.Write(run.PaletteBottom);
                writer.Write(run.X.Length); foreach (float x in run.X) writer.Write(x);
            }
        }
        return new(Convert.ToHexString(SHA256.HashData(bytes.ToArray())).ToLowerInvariant(),
            request.Layout.Width * request.Key.Density, 40 * request.Key.Density);
    }
    private static string PaintIdentity(Palettes[] paints)
    {
        using var bytes = new MemoryStream();
        foreach (var paint in paints) foreach (var state in new[] { paint.Normal, paint.Selected })
        { bytes.Write(state.Pixels); bytes.Write(BitConverter.GetBytes(state.Opacity)); }
        return Convert.ToHexString(SHA256.HashData(bytes.ToArray())).ToLowerInvariant();
    }
    private static Palette OverridePalette(byte[] rgb, PaletteKey key)
    {
        // One RGB triple is constant; otherwise one triple per inclusive
        // PaletteTop..PaletteBottom row. Extend the nearest colour outside.
        int rows = key.Bottom - key.Top + 1;
        if (rgb.Length != 3 && rgb.Length != rows * 3) return null;
        var pixels = new byte[40 * 4];
        for (int y = 0; y < 40; y++)
        {
            int row = rgb.Length == 3 ? 0 : Math.Clamp(y - key.Top, 0, rows - 1);
            Array.Copy(rgb, row * 3, pixels, y * 4, 3); pixels[y * 4 + 3] = 255;
        }
        return new Palette(pixels, key.Opacity / 255f);
    }
    private static Palette Sample(byte[] rgba, int width, int side, PaletteKey key)
    {
        // A composited main/ruby row can reach249 although each run is217.
        // Recover each run's gradient only from its own vertical range and
        // exact authored opacity, never the combined row's maximum alpha.
        int stride = width * 2 * 4, height = rgba.Length / stride;
        var rowLight = new int[40];
        var rowPixel = new int[40];
        Array.Fill(rowPixel, -1);
        for (int row = key.Top; row <= key.Bottom; row++)
        {
            int y = key.Row * 40 + row; if (y >= height) return null;
            for (int x = side * width; x < (side + 1) * width; x++)
            {
                int at = y * stride + x * 4;
                if (rgba[at + 3] != key.Opacity) continue;
                int light = rgba[at] * 2126 + rgba[at + 1] * 7152 + rgba[at + 2] * 722;
                if (light <= 1275000) continue;
                if (light > rowLight[row]) { rowLight[row] = light; rowPixel[row] = at; }
            }
        }
        if (Array.TrueForAll(rowPixel, at => at < 0)) return null;
        var pixels = new byte[160];
        for (int y = 0; y < 40; y++)
        {
            int nearest = y;
            for (int distance = 0; rowPixel[nearest] < 0; distance++)
            {
                if (y - distance >= 0 && rowPixel[y - distance] >= 0) nearest = y - distance;
                else if (y + distance < 40 && rowPixel[y + distance] >= 0) nearest = y + distance;
            }
            Array.Copy(rgba, rowPixel[nearest], pixels, y * 4, 3);
            pixels[y * 4 + 3] = 255;
        }
        return new Palette(pixels, key.Opacity / 255f);
    }


    public override void _EnterTree() => Consumers.Add(this);
    public override void _Process(double delta) => Refresh();
    private void Refresh()
    {
        bool eligible = EnhancedVectorText.Enabled && Wa2EngineMain.Engine?.Lang == Wa2EngineMain.Language.JP &&
            original.Texture is AtlasTexture atlas && atlas.Region.Position.Y == layout.Row * 40 &&
            atlas.Region.Size == new Vector2(layout.Width, 40);
        if (eligible && original.IsVisibleInTree())
        {
            if (EnhancedVectorText.ClearingCache) return;
            Pump();
            int density = PreparedDensity;
            Key key = new(layout.Special, layout.Row, density, paintIdentity);
            if (previousDensity != density || previousEpoch != cacheEpoch)
            { previousDensity = density; previousEpoch = cacheEpoch; active = null; presentation.Texture = null; SetActive(false); }
            // Active labels retain both immutable variants even after their
            // shared LRU entry retires. Otherwise an unusually large display
            // could make the visible labels evict and rebuild one another.
            if (active != null && active.Epoch == cacheEpoch) { }
            else if (Cache.TryGetValue(key, out var cached) && cached.Epoch == cacheEpoch)
                active = cached;
            else
            {
                SetActive(false);
                if (EnhancedVectorText.TitleFont != null && !Failed.Contains(key) && Scheduled.Count < 64 && Scheduled.Add(key))
                    Queue.Enqueue(new Pending(key, layout, paints));
            }
            if (active != null)
            {
                bool selected = original.Texture is AtlasTexture current && current.Region.Position.X > 0;
                presentation.Texture = selected ? active.Selected : active.Normal; SetActive(true);
            }
        }
        else if (!eligible) { active = null; presentation.Texture = null; SetActive(false); }
    }
    private void SetActive(bool value)
    {
        VectorActive = value; presentation.Visible = value;
        original.SelfModulate = value ? new Color(originalSelf.R, originalSelf.G, originalSelf.B, 0) : originalSelf;
    }
    private bool TryGetVisibleRequest(out Key key)
    {
        key = default;
        // Read current scene state, not previousDensity/active: another label
        // may not have processed this frame yet, or may hold an older pair.
        if (!GodotObject.IsInstanceValid(this) || !IsInsideTree() ||
            !EnhancedVectorText.Enabled || Wa2EngineMain.Engine?.Lang != Wa2EngineMain.Language.JP ||
            !GodotObject.IsInstanceValid(original) || !original.IsVisibleInTree() ||
            original.Texture is not AtlasTexture atlas || atlas.Region.Position.Y != layout.Row * 40 ||
            atlas.Region.Size != new Vector2(layout.Width, 40)) return false;
        int density = PreparedDensity;
        key = new(layout.Special, layout.Row, density, paintIdentity);
        return true;
    }
    private static void PrunePendingRequests()
    {
        if (Queue.Count == 0 && diskWorker == null) return;
        // Pump is scene-thread-only and runs at most once per frame. Reuse the
        // set so cold queue pruning does not allocate a set on every frame.
        VisibleRequests.Clear();
        foreach (EnhancedTitleVectorLabel consumer in Consumers)
            if (consumer.TryGetVisibleRequest(out Key key)) VisibleRequests.Add(key);
        int count = Queue.Count;
        for (int i = 0; i < count; i++)
        {
            Pending pending = Queue.Dequeue();
            if (VisibleRequests.Contains(pending.Key)) Queue.Enqueue(pending);
            else { Scheduled.Remove(pending.Key); DiskChecked.Remove(pending.Key); }
        }
        // The running job has already left Queue. Keep its scheduled identity
        // and epoch handling intact while its managed-only result drains.
    }
    private static void Pump()
    {
        if (TitleBakeWorkerActive || EnhancedVectorText.ClearingCache) return;
        ulong frame = Engine.GetProcessFrames(); if (lastFrame == frame) return; lastFrame = frame;
        if (cacheEpoch != EnhancedVectorText.CacheEpoch)
        {
            cacheEpoch = EnhancedVectorText.CacheEpoch; Cache.Clear(); CacheOrder.Clear(); cacheBytes = 0;
            Queue.Clear(); Scheduled.Clear(); Failed.Clear(); DiskChecked.Clear();
            titleStore = EnhancedTitleLabelStore.CreateContext(EnhancedVectorText.StoreDirectory);
        }
        PrunePendingRequests();
        if (diskWorker != null)
        {
            if (!diskWorker.IsCompleted) return;
            DiskResult result = diskWorker.GetAwaiter().GetResult(); // Probe catches optional I/O errors.
            diskWorker = null;
            if (result.Epoch == cacheEpoch)
            {
                if (result.Value != null)
                { Publish(result.Value); DiskHits++; Scheduled.Remove(result.Request.Key); }
                else if (VisibleRequests.Contains(result.Request.Key))
                { DiskChecked.Add(result.Request.Key); Queue.Enqueue(result.Request); }
                else Scheduled.Remove(result.Request.Key);
            }
            return;
        }
        if (worker != null)
        {
            if (!worker.IsCompleted) return;
            if (worker.IsCompletedSuccessfully)
            {
                Built built = worker.Result;
                if (built.Epoch == cacheEpoch)
                {
                    Publish(built);
                }
            }
            else { _ = worker.Exception; if (workingEpoch == cacheEpoch) Failed.Add(workingKey); }
            if (workingEpoch == cacheEpoch) Scheduled.Remove(workingKey);
            worker = null;
            return; // Texture publication gets its own frame budget.
        }
        if (Queue.Count == 0 || EnhancedVectorText.TitleFont == null) return;
        Pending pending = Queue.Peek();
        try
        {
            // Warm launches never render/read back font glyphs or rebuild masks.
            // Original artwork stays visible while the worker validates the pair.
            if (!DiskChecked.Contains(pending.Key))
            {
                var context = titleStore; var key = StoreKey(pending, EnhancedVectorText.BakeContext);
                int probeEpoch = cacheEpoch;
                diskWorker = Task.Run(() => ReadPair(pending, probeEpoch, context, key));
                Queue.Dequeue(); return;
            }
            foreach (Run run in pending.Layout.Runs) foreach (char cp in run.Text)
            {
                var key = new GlyphKey(cp, (int)MathF.Round(run.Size * Raster), run.Medium);
                if (!Glyphs.ContainsKey(key))
                {
                    FontFile font = run.Medium ? EnhancedVectorText.TitleRegularFont : EnhancedVectorText.TitleFont;
                    // The DB face above is already published from the common
                    // font-load result. An absent M face cannot become ready
                    // by blocking this request and every label behind it.
                    if (font == null) throw new InvalidOperationException("Title run face unavailable");
                    Glyph glyph = Extract(font, key);
                    if (glyph == null) throw new InvalidOperationException("Title glyph unavailable");
                    Glyphs.Add(key, glyph); ExtractedGlyphs++; return;
                }
            }
            workingKey = pending.Key; int epoch = workingEpoch = cacheEpoch;
            var glyphs = CollectGlyphs(pending);
            var capturedStore = titleStore; var capturedKey = StoreKey(pending, EnhancedVectorText.BakeContext);
            worker = Task.Run(() =>
            {
                Built built = Build(pending, epoch, glyphs);
                Interlocked.Increment(ref composedLabels);
                try { EnhancedTitleLabelStore.Write(capturedStore, capturedKey, new(built.Normal.Rgba, built.Selected.Rgba)); }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
                { Interlocked.Increment(ref diskFailures); }
                return built;
            });
            Queue.Dequeue();
        }
        catch (Exception) { Queue.Dequeue(); Scheduled.Remove(pending.Key); Failed.Add(pending.Key); }
    }
    private static Glyph[][] CollectGlyphs(Pending pending)
    {
        var glyphs = new Glyph[pending.Layout.Runs.Length][];
        for (int runIndex = 0; runIndex < glyphs.Length; runIndex++)
        {
            Run run = pending.Layout.Runs[runIndex]; glyphs[runIndex] = new Glyph[run.Text.Length];
            for (int i = 0; i < run.Text.Length; i++)
                glyphs[runIndex][i] = Glyphs[new GlyphKey(run.Text[i], (int)MathF.Round(run.Size * Raster), run.Medium)];
        }
        return glyphs;
    }
    private static DiskResult ReadPair(Pending request, int epoch, EnhancedTitleLabelStore.Context context, EnhancedTitleLabelStore.Key key)
    {
        Built built = null;
        try
        {
            if (EnhancedTitleLabelStore.TryRead(context, key, out var pixels))
                built = new Built(request.Key, epoch, new(key.Width, key.Height, pixels.Normal), new(key.Width, key.Height, pixels.Selected));
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        { Interlocked.Increment(ref diskFailures); }
        return new(request, epoch, built);
    }
    private static void Publish(Built built)
    {
        DiskChecked.Remove(built.Key);
        ImageTexture normal = null, selected = null;
        try
        {
            normal = Upload(built.Normal); selected = Upload(built.Selected);
            var value = new Cached(normal, selected, cacheEpoch, built.Normal.Rgba.LongLength + built.Selected.Rgba.LongLength);
            Cache[built.Key] = value; CacheOrder.Enqueue(built.Key); cacheBytes += value.Bytes; BuiltLabels++;
            while (cacheBytes > CacheBudget && CacheOrder.Count > 1)
            { Key old = CacheOrder.Dequeue(); if (Cache.Remove(old, out var removed)) cacheBytes -= removed.Bytes; }
        }
        catch (Exception) { normal?.Dispose(); selected?.Dispose(); Failed.Add(built.Key); }
    }
    private static ImageTexture Upload(ColoredPixels pixels)
    {
        using Image image = Image.CreateFromData(pixels.Width, pixels.Height, false, Image.Format.Rgba8, pixels.Rgba);
        var texture = ImageTexture.CreateFromImage(image);
        if (!GodotObject.IsInstanceValid(texture)) throw new InvalidOperationException("Title texture upload failed");
        return texture;
    }
    private static Glyph Extract(FontFile font, GlyphKey key)
    {
        int cp = key.Codepoint, fontPixels = key.Size;
        if (!font.HasChar(cp)) return null;
        int index = font.GetGlyphIndex(fontPixels, cp, 0); if (index == 0) return null;
        var size = new Vector2I(fontPixels, 0); font.RenderGlyph(0, size, index);
        int page = font.GetGlyphTextureIdx(0, size, index);
        if (page < 0 && (cp == 32 || cp == 0x3000) && font.GetGlyphUVRect(0, size, index).Size == Vector2.Zero)
            return new Glyph(0, 0, 0, 0, Array.Empty<byte>());
        if (page < 0) return null;
        Rect2 uv = font.GetGlyphUVRect(0, size, index); Vector2 offset = font.GetGlyphOffset(0, size, index);
        static bool Integral(float value) => float.IsFinite(value) && Math.Abs(value - MathF.Round(value)) < .001f;
        if (!Integral(uv.Position.X) || !Integral(uv.Position.Y) || !Integral(uv.Size.X) || !Integral(uv.Size.Y) ||
            !Integral(offset.X) || !Integral(offset.Y) || uv.Size.X > fontPixels * 2 || uv.Size.Y > fontPixels * 2) return null;
        using Image atlas = font.GetTextureImage(0, size, page);
        if (atlas == null || atlas.IsEmpty() || uv.Position.X < 0 || uv.Position.Y < 0 ||
            uv.End.X > atlas.GetWidth() || uv.End.Y > atlas.GetHeight()) return null;
        int channels = atlas.GetFormat() == Image.Format.La8 ? 2 : atlas.GetFormat() == Image.Format.Rgba8 ? 4 : 0;
        if (channels == 0) return null;
        using Image region = atlas.GetRegion(new Rect2I((int)uv.Position.X, (int)uv.Position.Y, (int)uv.Size.X, (int)uv.Size.Y));
        byte[] rgba = region.GetData(); int width = (int)uv.Size.X, height = (int)uv.Size.Y;
        if (rgba.Length != width * height * channels) return null;
        byte[] alpha = new byte[width * height];
        for (int i = 0; i < alpha.Length; i++) alpha[i] = rgba[i * channels + channels - 1];
        return new Glyph(width, height, (int)offset.X, (int)offset.Y, alpha);
    }
    private static Built Build(Pending request, int epoch, Glyph[][] glyphs)
    {
        Layout line = request.Layout; int width = line.Width * Raster, height = 40 * Raster;
        var masks = new EnhancedTitleLetteringMasks.MaskPlanes[glyphs.Length];
        for (int runIndex = 0; runIndex < glyphs.Length; runIndex++)
        {
            // Keep runs separate through shadow construction and opacity.
            // Their authored ordering is source-over (later runs on top).
            float[] ink = new float[width * height];
            Run run = line.Runs[runIndex]; int radius = (int)MathF.Round(run.Stroke * Raster);
            if (run.X.Length != glyphs[runIndex].Length || radius < 0 || radius > Raster ||
                !float.IsFinite(run.ScaleX) || run.ScaleX < .5f || run.ScaleX > 1)
                throw new InvalidDataException("Title run geometry");
            for (int i = 0; i < glyphs[runIndex].Length; i++)
            {
                Glyph glyph = glyphs[runIndex][i];
                if (run.ScaleX != 1)
                {
                    BlitCompressedGlyph(ink, width, height, glyph, (int)MathF.Round(run.X[i] * Raster),
                        (int)MathF.Round(run.Baseline * Raster), radius, run.ScaleX);
                    continue;
                }
                int left = (int)MathF.Round(run.X[i] * Raster) + glyph.X;
                int top = (int)MathF.Round(run.Baseline * Raster) + glyph.Y;
                for (int y = -radius; y < glyph.Height + radius; y++) for (int x = -radius; x < glyph.Width + radius; x++)
                {
                    int dx = left + x, dy = top + y; if (dx < 0 || dy < 0 || dx >= width || dy >= height) continue;
                    byte maximum = 0;
                    for (int yy = Math.Max(0, y - radius); yy <= Math.Min(glyph.Height - 1, y + radius); yy++)
                        for (int xx = Math.Max(0, x - radius); xx <= Math.Min(glyph.Width - 1, x + radius); xx++)
                            maximum = Math.Max(maximum, glyph.Alpha[yy * glyph.Width + xx]);
                    float a = maximum / 255f; int at = dy * width + dx;
                    ink[at] += a * (1 - ink[at]);
                }
            }
            masks[runIndex] = EnhancedTitleLetteringMasks.BuildPlanes(ink, width, height, Raster, line.Special, expandSpecialInk: false);
        }
        return Compose(request, epoch, masks, width, height);
    }
    private static void BlitCompressedGlyph(float[] ink, int width, int height, Glyph glyph,
        int originX, int baseline, int radius, float scaleX)
    {
        if (glyph.Width == 0 || glyph.Height == 0) return;
        int sourceWidth = checked(glyph.Width + radius * 2), sourceHeight = checked(glyph.Height + radius * 2);
        int outputWidth = Math.Max(1, (int)MathF.Round(sourceWidth * scaleX));
        // Stroke belongs to the uncompressed glyph. Scale its extended bearing
        // and coverage together; measured glyph origins already are final X.
        int left = originX + (int)MathF.Round((glyph.X - radius) * scaleX);
        int top = baseline + glyph.Y - radius;
        var strokedRow = new byte[sourceWidth];
        double ratio = (double)sourceWidth / outputWidth;
        for (int y = 0; y < sourceHeight; y++)
        {
            int dy = top + y; if (dy < 0 || dy >= height) continue;
            int sourceY = y - radius;
            for (int x = 0; x < sourceWidth; x++)
            {
                int sourceX = x - radius; byte maximum = 0;
                for (int yy = Math.Max(0, sourceY - radius); yy <= Math.Min(glyph.Height - 1, sourceY + radius); yy++)
                    for (int xx = Math.Max(0, sourceX - radius); xx <= Math.Min(glyph.Width - 1, sourceX + radius); xx++)
                        maximum = Math.Max(maximum, glyph.Alpha[yy * glyph.Width + xx]);
                strokedRow[x] = maximum;
            }
            // Exact area coverage at16x has bounded support and no ringing.
            // Only one glyph row is allocated; no Godot objects enter here.
            for (int x = 0; x < outputWidth; x++)
            {
                int dx = left + x; if (dx < 0 || dx >= width) continue;
                double start = x * ratio, end = (x + 1) * ratio, coverage = 0;
                int last = Math.Min(sourceWidth, (int)Math.Ceiling(end));
                for (int sourceX = (int)Math.Floor(start); sourceX < last; sourceX++)
                    coverage += strokedRow[sourceX] * (Math.Min(sourceX + 1, end) - Math.Max(sourceX, start));
                float a = (float)(coverage / (ratio * 255)); int at = dy * width + dx;
                ink[at] += a * (1 - ink[at]);
            }
        }
    }
    private readonly record struct PaintRow(float R, float G, float B, float Opacity);
    private static PaintRow[] ExpandPalette(Palette paint, int height)
    {
        var rows = new PaintRow[height];
        for (int y = 0; y < height; y++)
        {
            // Equivalent to sampling the old40-row palette at supersample
            // centres. Ruby can supply its own vertical sampling range.
            float row = (y + .5f) / Raster - .5f;
            int low = Math.Clamp((int)MathF.Floor(row), 0, 39), high = Math.Clamp((int)MathF.Floor(row) + 1, 0, 39);
            float fraction = row - MathF.Floor(row);
            float Channel(int channel) => (paint.Pixels[low * 4 + channel] * (1 - fraction) + paint.Pixels[high * 4 + channel] * fraction) / 255f;
            rows[y] = new PaintRow(Channel(0), Channel(1), Channel(2), paint.Opacity);
        }
        return rows;
    }
    private static Built Compose(Pending request, int epoch, EnhancedTitleLetteringMasks.MaskPlanes[] masks, int width, int height)
    {
        int outputWidth = request.Layout.Width * request.Key.Density, outputHeight = 40 * request.Key.Density;
        var normal = new byte[checked(outputWidth * outputHeight * 4)]; var selected = new byte[normal.Length];
        var normalPaint = new PaintRow[masks.Length][]; var selectedPaint = new PaintRow[masks.Length][];
        for (int i = 0; i < masks.Length; i++)
        {
            if (masks[i].Width != width || masks[i].Height != height || masks[i].Ink.Length != width * height || masks[i].VisibleShadow.Length != width * height)
                throw new InvalidDataException("Title run coverage extent");
            normalPaint[i] = ExpandPalette(request.Paints[i].Normal, height);
            selectedPaint[i] = ExpandPalette(request.Paints[i].Selected, height);
        }
        double ratio = (double)Raster / request.Key.Density, area = ratio * ratio;
        // Integrate premultiplied source-over at16x. No coloured16x planes are
        // allocated; only coverage planes, small row palettes and final bytes.
        for (int y = 0; y < outputHeight; y++) for (int x = 0; x < outputWidth; x++)
        {
            double left = x * ratio, right = (x + 1) * ratio, top = y * ratio, bottom = (y + 1) * ratio;
            double nr = 0, ng = 0, nb = 0, na = 0, sr = 0, sg = 0, sb = 0, sa = 0;
            int lastY = Math.Min(height, (int)Math.Ceiling(bottom)), lastX = Math.Min(width, (int)Math.Ceiling(right));
            for (int yy = (int)Math.Floor(top); yy < lastY; yy++)
            {
                double vertical = Math.Max(0, Math.Min(yy + 1, bottom) - Math.Max(yy, top));
                for (int xx = (int)Math.Floor(left); xx < lastX; xx++)
                {
                    double weight = vertical * Math.Max(0, Math.Min(xx + 1, right) - Math.Max(xx, left));
                    int source = yy * width + xx;
                    double pr = 0, pg = 0, pb = 0, pa = 0, qr = 0, qg = 0, qb = 0, qa = 0;
                    for (int run = 0; run < masks.Length; run++)
                    {
                        float ink = masks[run].Ink[source], shadow = masks[run].VisibleShadow[source];
                        Blend(normalPaint[run][yy], ink, shadow, ref pr, ref pg, ref pb, ref pa);
                        Blend(selectedPaint[run][yy], ink, shadow, ref qr, ref qg, ref qb, ref qa);
                    }
                    nr += pr * weight; ng += pg * weight; nb += pb * weight; na += pa * weight;
                    sr += qr * weight; sg += qg * weight; sb += qb * weight; sa += qa * weight;
                }
            }
            int at = (y * outputWidth + x) * 4;
            Encode(normal, at, nr, ng, nb, na, area); Encode(selected, at, sr, sg, sb, sa, area);
        }
        return new Built(request.Key, epoch, new ColoredPixels(outputWidth, outputHeight, normal), new ColoredPixels(outputWidth, outputHeight, selected));
    }
    private static void Blend(PaintRow paint, float ink, float shadow, ref double r, ref double g, ref double b, ref double alpha)
    {
        double a = Math.Clamp((ink + shadow) * paint.Opacity, 0, 1), behind = 1 - a;
        r = paint.Opacity * (paint.R * ink + (31f / 255) * shadow) + r * behind;
        g = paint.Opacity * (paint.G * ink + (45f / 255) * shadow) + g * behind;
        b = paint.Opacity * (paint.B * ink + (67f / 255) * shadow) + b * behind;
        alpha = a + alpha * behind;
    }
    private static void Encode(byte[] rgba, int at, double r, double g, double b, double alpha, double area)
    {
        static byte Byte(double value) => (byte)Math.Clamp((int)Math.Round(value * 255, MidpointRounding.ToEven), 0, 255);
        // Keep RGB premultiplied through GPU filtering at fractional display
        // scales. The shared shader applies inherited tint/alpha exactly once.
        rgba[at] = Byte(r / area); rgba[at + 1] = Byte(g / area); rgba[at + 2] = Byte(b / area);
        rgba[at + 3] = Byte(alpha / area);
    }
    public override void _ExitTree()
    {
        Consumers.Remove(this);
        if (GodotObject.IsInstanceValid(original)) original.SelfModulate = originalSelf;
        if (GodotObject.IsInstanceValid(presentation)) { presentation.Hide(); presentation.QueueFree(); }
        active = null; paints = null;
    }
}
