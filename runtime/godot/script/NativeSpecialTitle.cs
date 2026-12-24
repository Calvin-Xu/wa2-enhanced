// SPDX-License-Identifier: MIT
// Independently authored from measured atlas/input/dispatch contracts.
using Godot;
using System;
using System.Collections.Generic;

/// <summary>Original-backed Special story entry pages. See NATIVE_TITLE_POLICY.md.
/// Voice selector/player source candidate; production audio owner admission remains required.
/// </summary>
public partial class NativeSpecialTitle : Control
{
    public enum Page { Main, Mini, Extra, Novel, Voice }
    private static readonly string[] NovelScripts = {
        "5400", "5000", "5300", "5200", "5100", "7300", "7000", "7100", "7200"
    };
    private TitleMenu _owner;
    private Wa2EngineMain _engine;
    private Texture2D _labels, _background, _captions;
    private readonly Dictionary<Page, Control> _pages = new();
    private NativeVoiceDramaPlayer _voicePlayer;
    private TextureRect _voiceBackground, _voiceUnderlayLogo;
    private bool _voicePlayerTransition;
    public NativeVoiceDramaResourceOwner VoiceResourceOwner { get; private set; }
    // Own Special Voice selector hover cue is not borrowed from other pages.
    public bool QualifiedVoiceSelectorHoverCue = true; // Own4057F0/9211 initializer joined.
    public Page CurrentPage { get; private set; }
    public IReadOnlyDictionary<Page, Control> Pages => _pages;

    // Four independently qualified Special pages, settled presentation only.
    // Button geometry, focus routing and activation remain owned below.
    private sealed class PointerRow
    {
        public Button Button;
        public AtlasTexture NormalLabel, SelectedLabel, Description;
        public TextureRect Label, SelectedBackground;
    }
    private readonly Dictionary<Page, List<PointerRow>> _pointerRows = new();
    private readonly Dictionary<Page, TextureRect> _pointerDescriptions = new();
    private Texture2D _pointerLabels, _pointerBackgrounds, _pointerDescriptionAtlas, _pointerCaptions;
    private PointerRow _presentedPointerRow;
    private Page _presentedPointerPage;
    private Window _pointerWindow;
    private Vector2 _pointerPosition;
    private bool _pointerKnown;
    private AudioStream _pointerHoverStream;
    private Button _pointerSoundPrevious;
    private ulong _pointerMotionRevision, _pointerSoundRevision;

    private bool PointerSoundInputAvailable() => PointerPresentation &&
        IsVisibleInTree() && _owner.IsVisibleInTree() &&
        _pages.TryGetValue(CurrentPage, out var page) && page.IsVisibleInTree() &&
        _engine.State == Wa2EngineMain.GameState.TITLE &&
        _engine.UiMgr.UiQueue.Count > 0 && _engine.UiMgr.UiQueue.Peek() == _owner &&
        _owner.AnimationPlayer.CurrentAnimation != "close" &&
        GodotObject.IsInstanceValid(_pointerWindow) && _pointerWindow.HasFocus();

    private void ClearPointerSound()
    {
        _pointerSoundPrevious = null;
        _pointerSoundRevision = _pointerMotionRevision;
    }

    private void RefreshPointerSound(Button selected)
    {
        if (CurrentPage == Page.Voice && !QualifiedVoiceSelectorHoverCue)
        { ClearPointerSound(); return; }
        // Own Main/Mini/Novel/Extra selected-ID paths share resident cue9211.
        // Fresh owned-window motion is native safety, not keyboard parity.
        bool moved = _pointerSoundRevision != _pointerMotionRevision;
        _pointerSoundRevision = _pointerMotionRevision;
        if (moved && selected != null && selected != _pointerSoundPrevious)
        {
            _pointerHoverStream ??= ResourceLoader.Load<AudioStream>("res://assets/se/SE_9211.wa2wav");
            _engine.SoundMgr.PlaySysSe(_pointerHoverStream);
        }
        _pointerSoundPrevious = selected;
    }

    private bool PointerPresentation => NativePlayerMode.Enabled &&
        OS.GetEnvironment("WA2_TRIAL_COMPONENT") == "special" &&
        _engine.Lang == Wa2EngineMain.Language.JP;

    private static Texture2D RawAtlas(string path, Vector2I extent)
    {
        // UI atlas bytes must not inherit the active story EffectMode.
        byte[] bytes = Wa2Resource.LoadFileBuffer(path);
        using var image = new Godot.Image();
        if (bytes == null || image.LoadTgaFromBuffer(bytes) != Error.Ok || image.GetSize() != extent)
            throw new System.IO.InvalidDataException("Original Special title atlas unavailable: " + path);
        return EnhancedArtwork.PrepareUi(ImageTexture.CreateFromImage(image), path);
    }

    private void ConfigurePointerPresentation()
    {
        if (!PointerPresentation) return;
        // Initialize is called by TitleMenu.Open after the archive catalogue is loaded.
        _pointerLabels = RawAtlas("T0100.tga", new Vector2I(800, 1040));
        _pointerBackgrounds = RawAtlas("T0101.tga", new Vector2I(320, 80));
        _pointerDescriptionAtlas = RawAtlas("T0200.tga", new Vector2I(288, 520));
        _pointerCaptions = RawAtlas("T0201.tga", new Vector2I(288, 200));
        _pointerWindow = GetWindow();
        _pointerWindow.MouseExited += ClearPointer;
        _pointerWindow.FocusExited += ClearPointer;
        _pointerWindow.SizeChanged += ClearPointer;
    }

    private void ClearPointerVisuals()
    {
        var previous = _presentedPointerRow;
        if (previous == null) return;
        _presentedPointerRow = null;
        previous.Label.Texture = previous.NormalLabel;
        previous.SelectedBackground.Hide();
        if (_pointerDescriptions.TryGetValue(_presentedPointerPage, out var description)) description.Hide();
    }

    private void PresentPointerRow(PointerRow selected)
    {
        // Hit testing and fresh-motion sound ownership remain live. Only the
        // unchanged visual selection avoids normal/selected texture flips.
        if (ReferenceEquals(selected, _presentedPointerRow) &&
            (selected == null || _presentedPointerPage == CurrentPage)) return;
        ClearPointerVisuals();
        if (selected == null) return;
        selected.Label.Texture = selected.SelectedLabel;
        selected.SelectedBackground.Show();
        var description = _pointerDescriptions[CurrentPage];
        description.Texture = selected.Description;
        description.Show();
        _presentedPointerRow = selected;
        _presentedPointerPage = CurrentPage;
    }

    private void ClearPointer()
    {
        _pointerKnown = false;
        ClearPointerSound();
        ClearPointerVisuals();
    }

    private void SyncVoiceBackgroundVisibility()
    {
        if (GodotObject.IsInstanceValid(_voiceBackground))
            _voiceBackground.Visible = IsVisibleInTree() && CurrentPage == Page.Voice &&
                _voicePlayer?.IsOpen == true && VoiceResourceOwner?.IsOpen == true;
    }

    public override void _ExitTree()
    {
        VisibilityChanged -= SyncVoiceBackgroundVisibility;
        if (GodotObject.IsInstanceValid(_owner))
            _owner.VisibilityChanged -= SyncVoiceBackgroundVisibility;
        // BG is deliberately hosted outside this page subtree to preserve the
        // existing title-particle draw order. This page still owns its lifetime.
        if (GodotObject.IsInstanceValid(_voiceBackground))
        { _voiceBackground.Hide(); _voiceBackground.QueueFree(); }

        if (GodotObject.IsInstanceValid(_pointerWindow))
        {
            _pointerWindow.MouseExited -= ClearPointer;
            _pointerWindow.FocusExited -= ClearPointer;
            _pointerWindow.SizeChanged -= ClearPointer;
        }
        _pointerKnown = false;
    }

    public override void _Input(InputEvent input)
    {
        if (_pointerRows.Count == 0 || !GodotObject.IsInstanceValid(_pointerWindow) ||
            input is not InputEventMouse mouse ||
            input is not InputEventMouseMotion && input is not InputEventMouseButton ||
            mouse.WindowId != _pointerWindow.GetWindowId() ||
            !float.IsFinite(mouse.Position.X) || !float.IsFinite(mouse.Position.Y)) return;
        if (input is InputEventMouseButton cancel && cancel.ButtonIndex == MouseButton.Right &&
            cancel.Pressed && HandleVoiceSelectorCancel())
        {
            _pointerPosition = mouse.Position; _pointerKnown = true;
            GetViewport().SetInputAsHandled(); return;
        }
        if (!PointerSoundInputAvailable())
            ClearPointerSound();
        else if (input is InputEventMouseButton)
            _pointerSoundRevision = _pointerMotionRevision;
        else if (input is InputEventMouseMotion motion &&
            float.IsFinite(motion.Relative.X) && float.IsFinite(motion.Relative.Y) &&
            motion.Relative != Vector2.Zero &&
            (!_pointerKnown || mouse.Position != _pointerPosition))
            _pointerMotionRevision++;
        _pointerPosition = mouse.Position;
        _pointerKnown = true;
    }

    public override void _Process(double delta)
    {
        if (_pointerRows.Count == 0) return;
        // Preserve the last label's atlas while own phase2/3 fades the frozen
        // selector. Selected additive glows are separately hidden below.
        if (_voicePlayerTransition) { ClearPointerSound(); return; }
        if (!PointerPresentation || !IsVisibleInTree() || !_owner.IsVisibleInTree() ||
            !_pointerRows.TryGetValue(CurrentPage, out var rows) ||
            !_pages[CurrentPage].IsVisibleInTree() ||
            _engine.State != Wa2EngineMain.GameState.TITLE ||
            _engine.UiMgr.UiQueue.Count == 0 || _engine.UiMgr.UiQueue.Peek() != _owner ||
            _owner.AnimationPlayer.CurrentAnimation == "close" ||
            !GodotObject.IsInstanceValid(_pointerWindow) || !_pointerKnown || !_pointerWindow.HasFocus())
        {
            ClearPointerVisuals();
            RefreshPointerSound(null);
            return;
        }
        Button selected = null;
        PointerRow selectedRow = null;
        // This is native exact-window ownership safety, not a claim that the
        // original frame availability global is identical to OS focus state.
        foreach (var row in rows)
        {
            var button = row.Button;
            if (button.Disabled || !button.IsVisibleInTree() || button.MouseFilter == MouseFilterEnum.Ignore) continue;
            var transform = button.GetGlobalTransformWithCanvas();
            float determinant = transform.Determinant();
            if (!float.IsFinite(determinant) || determinant == 0) continue;
            Vector2 point = transform.AffineInverse() * _pointerPosition;
            if (!float.IsFinite(point.X) || !float.IsFinite(point.Y) ||
                !new Rect2(Vector2.Zero, button.Size).HasPoint(point)) continue;
            selectedRow = row;
            selected = button;
            break;
        }
        PresentPointerRow(selectedRow);
        RefreshPointerSound(selected);
    }

    public void Initialize(TitleMenu owner, Wa2EngineMain engine)
    {
        _owner = owner; _engine = engine;
        Name = "NativeSpecialPages";
        MouseFilter = MouseFilterEnum.Ignore;
        Size = new Vector2(1280, 720);
        _labels = ResourceLoader.Load<Texture2D>("res://assets/grp/T0100.wa2tex");
        _background = ResourceLoader.Load<Texture2D>("res://assets/grp/T0101.wa2tex");
        _captions = ResourceLoader.Load<Texture2D>("res://assets/grp/T0201.wa2tex");
        if (_labels.GetSize() != new Vector2(800, 1040) || _captions.GetSize() != new Vector2(288, 200))
            throw new InvalidOperationException("Unrecognized Special title atlas");
        ConfigurePointerPresentation();
        // Keep all existing story/title entries independent of new Voice assets.
        // Own427836 loads this background only after an ordinary group activation.
        _voiceBackground = Image(null,Vector2.Zero); _voiceBackground.Size = new Vector2(1280,720);
        _voiceBackground.Name = "OriginalVoiceSelectorBackground";
        _voiceBackground.Hide();
        // Opaque VoiceBG goes below the EXISTING title snow owner; player/UI
        // remains in SpecialPages above it. No particle model/clock/state edit.
        var titleSnow = _owner.GetNode<Node2D>("GPUParticles2D");
        _owner.AddChild(_voiceBackground);
        _owner.MoveChild(_voiceBackground,titleSnow.GetIndex());
        VisibilityChanged += SyncVoiceBackgroundVisibility;
        _owner.VisibilityChanged += SyncVoiceBackgroundVisibility;
        _voiceUnderlayLogo = Image(null,new Vector2(264,0));
        _voiceUnderlayLogo.Name = "OriginalVoiceUnderlayTitleLogo";
        _voiceUnderlayLogo.Size = new Vector2(752,448);
        _voiceUnderlayLogo.Hide(); AddChild(_voiceUnderlayLogo);
        CreatePage(Page.Main, 0, new[] { 0, 1, 2, 3, -1, -1, 22, 24 },
            new[] { 390, 390, 390, 390, 0, 0, 390, 65 });
        CreatePage(Page.Mini, 1, new[] { 4, 5, -1, -1, -1, 21, 22, 23 },
            new[] { 390, 390, 0, 0, 0, 390, 390, 65 });
        CreatePage(Page.Extra, 4, new[] { 20, -1, -1, -1, -1, 21, 22, 23 },
            new[] { 390, 0, 0, 0, 0, 390, 390, 390 });
        CreatePage(Page.Novel, 2, new[] { 6, 7, 8, 9, 10, 25, 11, 12, 13, 21, 22, 23 },
            new[] { 390, 390, 390, 390, 390, 390, 390, 390, 390, 390, 390, 390 });
        CreatePage(Page.Voice, NativeVoiceDramaPolicy.CaptionAtlasRow,
            new[] { 14,15,16,17,18,19,22,23 }, new[] { 390,390,390,390,390,390,390,65 });
        Hide();
    }

    private static AtlasTexture Slice(Texture2D atlas, int x, int y, int width, int height) =>
        new() { Atlas = atlas, Region = new Rect2(x, y, width, height) };

    private static TextureRect Image(Texture2D texture, Vector2 position) =>
        new() { Texture = texture, Position = position, MouseFilter = MouseFilterEnum.Ignore };

    private void CreatePage(Page page, int caption, int[] rows, int[] widths)
    {
        var group = new Control { Name = page.ToString(), MouseFilter = MouseFilterEnum.Ignore, Visible = false };
        AddChild(group); _pages.Add(page, group);
        bool pointerOwned = _pointerLabels != null &&
            (page == Page.Main || page == Page.Mini || page == Page.Novel || page == Page.Extra || page == Page.Voice);
        if (pointerOwned) _pointerRows.Add(page, new List<PointerRow>());
        // The four qualified Japanese page paths use original raw UI atlases;
        // unconfigured sessions retain their existing imported texture path.
        group.AddChild(Image(Slice(pointerOwned ? _pointerCaptions : _captions, 0, caption * 40, 288, 40), new Vector2(496, 648)));
        for (int i = 0; i < rows.Length; i++)
        {
            if (rows[i] < 0) continue;
            int index = i, row = rows[i], width = widths[i], x = 640 - width / 2, y = 312 + 40 * i;
            int labelX = 440, backgroundX = 480;
            if (page == Page.Novel)
            {
                // Measured original hit rectangles; atlas drawing extends beyond the hit width.
                x = i < 5 ? 220 : i < 9 ? 660 : 445;
                y = i < 5 ? 312 + 40 * i : i < 9 ? 312 + 40 * (i - 5) : 512 + 40 * (i - 9);
                labelX = i < 5 ? 220 : i < 9 ? 660 : 440;
                backgroundX = i < 5 ? 260 : i < 9 ? 700 : 480;
            }
            var button = new Button {
                Name = "Entry" + i, Position = new Vector2(x, y), Size = new Vector2(width, 32),
                Flat = true, FocusMode = FocusModeEnum.All,
                Disabled = page == Page.Main && i == 2
            };
            // Empty native styles prevent an unrelated Godot focus/hover rectangle.
            foreach (string state in new[] { "normal", "hover", "pressed", "focus", "disabled" })
                button.AddThemeStyleboxOverride(state, new StyleBoxEmpty());
            group.AddChild(button);
            var backgroundAtlas = pointerOwned ? _pointerBackgrounds : _background;
            var labelAtlas = pointerOwned ? _pointerLabels : _labels;
            var normalBackground = Slice(backgroundAtlas, 0, 0, 320, 40);
            var hoverBackground = Slice(backgroundAtlas, 0, 40, 320, 40);
            var normalLabel = Slice(labelAtlas, 0, row * 40, 400, 40);
            var hoverLabel = Slice(labelAtlas, 400, row * 40, 400, 40);
            var background = Image(normalBackground, new Vector2(backgroundX - x, 0));
            var label = Image(normalLabel, new Vector2(labelX - x, 0));
            button.AddChild(background); button.AddChild(label);
            EnhancedTitleVectorLabel.Attach(label, true, row);
            if (button.Disabled)
            {
                button.TooltipText = "この項目はまだ利用できません。";
                label.Modulate = new Color(1, 1, 1, 0.5f);
            }
            if (pointerOwned)
            {
                // Original31+i property3 is a separate ADD/SRCALPHA/ONE layer,
                // between normal background104e and label1050; never replace normal.
                var selected = Image(hoverBackground, new Vector2(backgroundX - x, 0));
                selected.Name = "OriginalSelectedBackground";
                selected.Material = new CanvasItemMaterial { BlendMode = CanvasItemMaterial.BlendModeEnum.Add };
                selected.Hide();
                button.AddChild(selected);
                button.MoveChild(selected, 1);
                _pointerRows[page].Add(new PointerRow {
                    Button = button, NormalLabel = normalLabel, SelectedLabel = hoverLabel,
                    Label = label, SelectedBackground = selected,
                    Description = Slice(_pointerDescriptionAtlas, 0, row * 20, 288, 20)
                });
            }
            else
            {
                void Highlight(bool active)
                {
                    label.Texture = active ? hoverLabel : normalLabel;
                    background.Texture = active ? hoverBackground : normalBackground;
                }
                button.MouseEntered += () => { if (!button.Disabled) Highlight(true); };
                button.MouseExited += () => { if (!button.HasFocus()) Highlight(false); };
                button.FocusEntered += () => { if (!button.Disabled) Highlight(true); };
                button.FocusExited += () => Highlight(false);
            }
            button.ButtonDown += () => {
                if (button.Disabled || !IsVisibleInTree() || _engine.State != Wa2EngineMain.GameState.TITLE ||
                    _engine.UiMgr.UiQueue.Count == 0 || _engine.UiMgr.UiQueue.Peek() != _owner) return;
                // Own Voice Back is405930/9213. Other actual selections
                // retain the already-single StartButton9212 stream.
                _engine.SoundMgr.PlaySysSe(page == Page.Voice && index == 7
                    ? ResourceLoader.Load<AudioStream>("res://assets/se/SE_9213.wa2wav")
                    : _owner.StartButton.ClickStream);
                Activate(page, index);
            };
        }
        if (pointerOwned)
        {
            var description = Image(Slice(_pointerDescriptionAtlas, 0, 0, 288, 20), new Vector2(496, 648));
            description.Name = "OriginalPointerDescription";
            description.Hide();
            group.AddChild(description);
            _pointerDescriptions.Add(page, description);
        }
    }

    private void Activate(Page page, int index)
    {
        if (page == Page.Main)
        {
            if (index == 0) ShowPage(Page.Mini);
            else if (index == 1) ShowPage(Page.Novel);
            else if (index == 2 && VoiceResourceOwner != null) ShowPage(Page.Voice);
            else if (index == 3) ShowPage(Page.Extra);
            else if (index == 6) _engine.UiMgr.OpenOptionsMenu();
            else if (index == 7) TrialQuit.Request(this, "title_menu");
            return;
        }
        if (page == Page.Voice)
        {
            if (index < NativeVoiceDramaPolicy.GroupCount) OpenVoiceGroup(index);
            else if (index == 6) _engine.UiMgr.OpenOptionsMenu();
            else if (index == 7) ReturnVoiceSelectorToMain();
            return;
        }
        if (page == Page.Novel)
        {
            if (index < NovelScripts.Length) _owner.StartSpecialScript(NovelScripts[index]);
            else if (index == 9) _engine.UiMgr.OpenLoadMenu();
            else if (index == 10) _engine.UiMgr.OpenOptionsMenu();
            else if (index == 11) ShowPage(Page.Main);
            return;
        }
        if (page == Page.Mini && index < 2) _owner.StartSpecialScript(index == 0 ? "6001" : "6101");
        else if (page == Page.Extra && index == 0) _owner.StartSpecialScript("4000");
        else if (index == 5) _engine.UiMgr.OpenLoadMenu();
        else if (index == 6) _engine.UiMgr.OpenOptionsMenu();
        else if (index == 7) ShowPage(Page.Main);
    }

    private void ReturnVoiceSelectorToMain()
    {
        // Own42793E/4279B4 returns from Voice selector with originalBGM31.
        // Player->selector return does not call this or restart title music.
        ShowPage(Page.Main); _engine.SoundMgr.PlayBgm(31);
    }
    public bool HandleVoiceSelectorCancel()
    {
        if (CurrentPage != Page.Voice || _voicePlayerTransition ||
            _voicePlayer?.IsOpen == true || !PointerSoundInputAvailable()) return false;
        _engine.SoundMgr.PlaySysSe(ResourceLoader.Load<AudioStream>("res://assets/se/SE_9213.wa2wav"));
        ReturnVoiceSelectorToMain(); return true;
    }

    public void InstallVoiceResourceOwner(NativeVoiceDramaResourceOwner owner)
    {
        if (_voicePlayer?.IsOpen == true) throw new InvalidOperationException("Voice owner cannot change during playback invocation");
        if (VoiceResourceOwner != owner && _voicePlayer != null)
        { _voicePlayer.QueueFree(); _voicePlayer = null; }
        VoiceResourceOwner = owner;
        if (_pages.TryGetValue(Page.Main,out var main))
        {
            var button = main.GetNode<Button>("Entry2"); button.Disabled = owner == null;
            button.TooltipText = owner == null ? "この項目はまだ利用できません。" : "";
            foreach (Node child in button.GetChildren()) if (child is TextureRect texture) texture.Modulate = Colors.White;
        }
    }

    private void OpenVoiceGroup(int group)
    {
        if (VoiceResourceOwner == null) throw new InvalidOperationException("Special Voice audio/resource context is not admitted");
        if (_voiceBackground.Texture == null)
            _voiceBackground.Texture = RawAtlas("BG_VoiceDrama.tga",new Vector2I(1280,720));
        if (_voicePlayer == null)
        {
            _voicePlayer = new NativeVoiceDramaPlayer(); AddChild(_voicePlayer);
            _voicePlayer.Initialize(_owner,_engine,VoiceResourceOwner);
            _voicePlayer.TransitionUnderlay = SetVoicePlayerUnderlay;
            _voicePlayer.ReturnedToVoiceSelector = () => {
                _voicePlayerTransition = false;
                _pages[Page.Voice].Modulate = Colors.White;
                _voiceUnderlayLogo.Modulate = Colors.White;
                ShowPage(Page.Voice);
                // CompleteClose has retired actual player ownership before return.
                SyncVoiceBackgroundVisibility();
            };
        }
        _voicePlayer.OpenGroup(group,_pointerKnown ? _pointerPosition : (Vector2?)null);
        // Both player and resource invocation are now open. Resource Close
        // retires its background before the first closing sample.
        SyncVoiceBackgroundVisibility(); ClearPointerSound();
        // Logical group/selection reset must not discard owned OS pointer
        // coordinates. A stationary cursor can reselect on ordinary return.
    }

    private void SetVoicePlayerUnderlay(int alpha, bool settled)
    {
        // BeginClose calls ResourceOwner.Close before this phase callback.
        // Restore the existing Main backdrop before drawing closing sample0.
        SyncVoiceBackgroundVisibility();
        if (!_voicePlayerTransition)
        {
            _voicePlayerTransition = true;
            // Original phases force31..38 additive selectedglow hidden, but
            // retain selected11..18 label source cells until ordinary return.
            foreach (var row in _pointerRows[Page.Voice]) row.SelectedBackground.Hide();
        }
        var color = new Color(1,1,1,Math.Clamp(alpha,0,255)/255f);
        _pages[Page.Voice].Modulate = color;
        _voiceUnderlayLogo.Modulate = color;
        _pages[Page.Voice].Visible = !settled;
        _voiceUnderlayLogo.Visible = !settled;
        ClearPointerSound();
    }

    public void ShowPage(Page page)
    {
        // Clear the old page's art without discarding a stationary owned pointer;
        // the next process pass can select the newly visible page's rectangle.
        ClearPointerVisuals();
        ClearPointerSound();
        foreach (var pair in _pages) pair.Value.Visible = pair.Key == page;
        CurrentPage = page;
        SyncVoiceBackgroundVisibility();
        if (page == Page.Voice && _voiceUnderlayLogo.Texture == null)
            // Native current Title already choosesT0011. This preserves that
            // explicit domain, not a fabricated read of original4BF380.
            _voiceUnderlayLogo.Texture = RawAtlas("T0011.tga",new Vector2I(752,448));
        _voiceUnderlayLogo.Visible = page == Page.Voice;
        Show();
    }
}
