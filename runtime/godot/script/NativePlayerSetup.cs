// SPDX-License-Identifier: MIT
// Original game assets stay external. Setup wording is independently authored.
using Godot;
using System;
using System.IO;
using System.Threading.Tasks;

public partial class NativePlayerSetup : Control
{
    public string EnhancedComponent { get; set; }
    private PlayerProfile profile;
    private Label status;
    private Button choose, launch;
    private Button back;
    private LineEdit selected;
    private ColorRect enhancedBackground;
    private bool busy;
    private string component;

    public override void _Ready()
    {
        EnhancedFlowTrace.Mark("setup.ready.begin");
        if (EnhancedRuntime.Available) EnhancedMainWindowAppearance.Attach(GetTree().Root);
        if (EnhancedRuntime.Available && EnhancedComponent == null)
        {
            GetParent().CallDeferred(Node.MethodName.AddChild, new EnhancedLauncher { Name = "EnhancedLauncher" });
            QueueFree(); return;
        }
        if (EnhancedRuntime.Available) EnhancedRuntime.Initialize();
        if (EnhancedRuntime.Available) EnhancedDisplayPacing.Attach(GetTree().Root);
        GetTree().Root.TransparentBg = !EnhancedRuntime.Available;
        EnhancedRuntime.ApplyRenderFrameLimit();
        component = EnhancedComponent ?? ProjectSettings.GetSetting("wa2_trial/component").AsString();
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        if (EnhancedRuntime.Available) EnhancedUiTheme.Attach(this);
        else Theme = new Theme { DefaultFont = EnhancedCompanionFont.CreateDefaultFont(true) };
        var background = new ColorRect { Color = EnhancedRuntime.Available ? EnhancedUiTheme.Background : new Color(0.04f, 0.055f, 0.075f) };
        background.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect); AddChild(background);
        if (EnhancedRuntime.Available)
        {
            enhancedBackground = background;
            EnhancedUiTheme.Changed += UpdateEnhancedBackground;
        }
        var panel = new VBoxContainer { Position = new Vector2(120, 160), Size = new Vector2(1040, 400) };
        panel.AddThemeConstantOverride("separation", 22); AddChild(panel);
        var title = new Label { Text = component == "special" ? "WHITE ALBUM2 — Special" : "WHITE ALBUM2" };
        title.AddThemeFontSizeOverride("font_size", 32); panel.AddChild(title);
        panel.AddChild(new Label { Text = "日本語版 EXTENDED EDITION のインストール先を選択してください。" });
        selected = new LineEdit { PlaceholderText = "ゲームデータのフォルダー", CustomMinimumSize = new Vector2(0, 46) };
        panel.AddChild(selected);
        choose = new Button { Text = "フォルダーを選択", CustomMinimumSize = new Vector2(0, 48) };
        choose.Pressed += Choose; panel.AddChild(choose);
        launch = new Button { Text = "起動", CustomMinimumSize = new Vector2(0, 48) };
        launch.Pressed += () => Start(selected.Text); panel.AddChild(launch);
        status = new Label { Text = "セーブデータと設定は自動的に保存されます。", AutowrapMode = TextServer.AutowrapMode.WordSmart };
        panel.AddChild(status);
        if (EnhancedRuntime.Available)
        {
            string previous = EnhancedRuntime.LastComponent;
            bool returnToPrevious = (previous is "base" or "special") && previous != component;
            back = new Button { Text = returnToPrevious ? "前のゲームに戻る" : "ゲームの選択に戻る", CustomMinimumSize = new Vector2(0, 44) };
            back.Pressed += () => ReturnToSelection(returnToPrevious ? previous : null);
            panel.AddChild(back);
        }
        try
        {
            // Explicitly named development isolation only; normal apps need no
            // argument, environment variable, output picker or developer SDK.
            string root = OS.GetUserDataDir();
            string[] args = OS.GetCmdlineUserArgs();
            if (EnhancedRuntime.Available)
            {
                EnhancedRuntime.ConfigureLaunch();
                root = EnhancedRuntime.ProfileRoot ?? root;
            }
            else if (args.Length != 0)
            {
                if (!OS.IsDebugBuild() || args.Length != 2 || args[0] != "--profile-root")
                    throw new PlayerProfileException("invalid_launch_arguments");
                root = args[1];
            }
            profile = PlayerProfile.Open(root, component);
            if (profile.DataPath != null)
            {
                selected.Text = profile.DataPath;
                // Validation can await disk reads. Normal boots remain blank
                // until the original startup, and reveal setup only on error.
                if (EnhancedRuntime.Available) Hide();
                Start(profile.DataPath);
            }
            else if (EnhancedRuntime.Available && EnhancedRuntime.LastComponent != null)
                status.Text = "このゲームのデータがまだ設定されていません。インストール先を選択してください。下のボタンで戻ることもできます。";
        }
        catch (Exception error)
        {
            if (EnhancedRouteCoordinator.IsPreparation)
            {
                try { EnhancedRoutePreparationWorker.WriteFailure(EnhancedRouteCoordinator.PrepareDirectory, "", error.ToString()); }
                finally { GetTree().Quit(1); }
                return;
            }
            ShowError(error); choose.Disabled = true; launch.Disabled = true; selected.Editable = false;
        }
        EnhancedFlowTrace.Mark("setup.ready.end");
    }

    public override void _ExitTree()
    {
        EnhancedUiTheme.Changed -= UpdateEnhancedBackground;
        profile?.Dispose(); profile = null;
    }

    private void UpdateEnhancedBackground()
    { if (GodotObject.IsInstanceValid(enhancedBackground)) enhancedBackground.Color = EnhancedUiTheme.Background; }

    private void ReturnToSelection(string previous)
    {
        if (busy) return;
        busy = true; Hide(); profile?.Dispose(); profile = null;
        Node next = previous == null
            ? new EnhancedLauncher { Name = "EnhancedLauncher", ShowSetupChooser = true }
            : new NativePlayerSetup { Name = "NativePlayerSetup", EnhancedComponent = previous };
        GetParent().CallDeferred(Node.MethodName.AddChild, next);
        QueueFree();
    }

    private void Choose()
    {
        if (busy || profile == null) return;
        var dialog = new FileDialog { Access = FileDialog.AccessEnum.Filesystem,
            FileMode = FileDialog.FileModeEnum.OpenDir, UseNativeDialog = true, Title = "ゲームデータのフォルダーを選択" };
        AddChild(dialog);
        dialog.DirSelected += path => { selected.Text = path; dialog.QueueFree(); Start(path); };
        dialog.Canceled += () => dialog.QueueFree();
        dialog.PopupCenteredRatio(0.7f);
    }

    public async void Start(string path)
    {
        if (busy || profile == null) return;
        EnhancedFlowTrace.Mark("setup.start.begin");
        busy = true; choose.Disabled = true; launch.Disabled = true; selected.Editable = false;
        if (back != null) back.Disabled = true;
        status.Text = "ゲームデータを確認しています…";
        try
        {
            EnhancedFlowTrace.Mark("setup.validation.await.begin");
            string validated = await Task.Run(() => {
                EnhancedFlowTrace.Mark("setup.validation.worker.begin");
                string value = PlayerData.Validate(path, component);
                EnhancedFlowTrace.Mark("setup.validation.worker.end");
                return value;
            });
            EnhancedFlowTrace.Mark("setup.validation.await.end");
            if (!GodotObject.IsInstanceValid(this) || !IsInsideTree()) return;
            EnhancedFlowTrace.Mark("setup.saved_files.begin");
            ValidateSavedFiles();
            EnhancedFlowTrace.Mark("setup.saved_files.end");
            EnhancedFlowTrace.Mark("setup.select_profile.begin");
            profile.SelectData(validated);
            EnhancedFlowTrace.Mark("setup.select_profile.end");
            if (EnhancedRuntime.Available) Hide();
            EnhancedFlowTrace.Mark("setup.session.begin");
            NativePlayerMode.Begin(profile);
            GetTree().Root.AddChild(new NativePlayerSession { Name = "NativePlayerSession", Profile = profile });
            profile = null; // The root owns the lease after the setup scene exits.
            if (TrialBgmSequence.Enabled) GetTree().Root.AddChild(new TrialQuit { Name = "TrialQuit" });
            GetTree().Root.AddChild(new TrialResourceHost { Name = "TrialResourceHost" });
            if (EnhancedRuntime.Available && !EnhancedRouteCoordinator.IsPreparation)
            {
                GetTree().Root.AddChild(new EnhancedSessionHost { Name = "EnhancedSessionHost" });
                EnhancedRuntime.RememberStartedComponent(component);
            }
            EnhancedFlowTrace.Mark("setup.session.end");
            EnhancedFlowTrace.Mark("setup.start.end");
        }
        catch (Exception error)
        {
            if (EnhancedRouteCoordinator.IsPreparation)
            {
                EnhancedRoutePreparationWorker.WriteFailure(EnhancedRouteCoordinator.PrepareDirectory, "", error.ToString());
                GetTree().Quit(1); return;
            }
            if (!GodotObject.IsInstanceValid(this) || !IsInsideTree()) return;
            busy = false; choose.Disabled = false; launch.Disabled = false; selected.Editable = true;
            if (back != null) back.Disabled = false;
            ShowError(error);
        }
    }

    private void ValidateSavedFiles()
    {
        string sys = Path.Combine(profile.SavePath, "sys.sav");
        if (System.IO.File.Exists(sys) && new FileInfo(sys).Length != 0x26a000)
            throw new PlayerProfileException("system_save_invalid");
        string settings = Path.Combine(profile.SavePath, "SYSTEM.ini");
        if (System.IO.File.Exists(settings))
        {
            var config = new ConfigFile();
            if (new FileInfo(settings).Length > 65536 || config.Load(settings) != Error.Ok)
                throw new PlayerProfileException("settings_invalid");
        }
    }

    private void ShowError(Exception error)
    {
        if (EnhancedRuntime.Available) Show();
        string code = error is PlayerDataException data ? data.Code : error is PlayerProfileException storage ? storage.Code : "io_error";
        status.Text = code switch {
            "data_directory_missing" => "ゲームデータが見つかりません。移動先のフォルダーを選択してください。セーブデータは保持されています。",
            "component_executable_missing" => component == "special" ? "WA2_Special.exe があるフォルダーを選択してください。" : "WA2.exe があるフォルダーを選択してください。",
            "data_file_missing" => "ゲームデータの一部が見つかりません。完全なインストール先を選択してください。",
            "data_size_mismatch" or "data_header_mismatch" or "data_digest_mismatch" => "確認済みの日本語版 EXTENDED EDITION のデータと一致しません。元のインストール先を選択してください。",
            "profile_in_use" => "このゲームはすでに起動しています。先に開いているウィンドウを終了してください。",
            "profile_metadata_invalid" => "保存先の情報を読み込めません。既存のファイルは変更していません。",
            "system_save_invalid" or "settings_invalid" => "既存の設定またはシステムデータを読み込めません。ファイルは変更していません。",
            "profile_data_overlap" or "profile_link" => "セーブデータの保存先を確認できません。ゲームデータとは別の場所が必要です。",
            "absolute_path_required" => "ゲームデータのフォルダーを選択してください。",
            _ => "起動できませんでした。フォルダーの場所とアクセス権を確認してください。"
        };
        if (error is PlayerDataException member && member.Member.Length > 0) status.Text += "\n" + member.Member;
        GD.Print("Player setup: " + code); // No dialogue, assets or full user paths.
    }
}
