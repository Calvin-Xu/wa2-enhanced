// SPDX-License-Identifier: MIT
// Personal mining preferences; never write Memento's settings or game saves.
using Godot;
using System;
using System.IO;
using Environment = System.Environment;

public static class EnhancedLookupSettings
{
    public static bool Enabled { get; private set; } = true;
    public static string Modifier { get; private set; } = "shift";
    public static string DictionaryPath { get; private set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library/Preferences/memento/dictionaries.sqlite");
    // Imported private data, not a dependency on a developer's source checkout.
    public static string DeconjugationDataPath => Path.Combine(EnhancedRuntime.ProfileRoot ?? OS.GetUserDataDir(),
        "enhanced", "lookup", "memento-deconjugation-v1.json");
    public static string AnkiConfig { get; private set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library/Preferences/memento/anki_connect.json");
    public static string RecursiveDeck { get; private set; } = "WA2::Dictionary";
    public static string GameDeck { get; private set; } = "";
    public static bool RecursiveLookups { get; private set; } = true;
    public static bool CaptureHistory { get; private set; } = true;
    public static int SceneCacheMiB { get; private set; } = 128;
    public static string FontFamily { get; private set; } = "";
    public static int FontSize { get; private set; } = 24;
    public static event Action Changed;
    private static bool loaded;
    private static string FilePath => Path.Combine(EnhancedRuntime.ProfileRoot ?? OS.GetUserDataDir(), "enhanced-mining.cfg");
    public static void Initialize()
    {
        if (loaded) return; loaded = true;
        using var c = new ConfigFile();
        if (c.Load(FilePath) != Error.Ok) return;
        Enabled = c.GetValue("lookup", "enabled", true).AsBool();
        string modifier = c.GetValue("lookup", "modifier", "shift").AsString();
        if (modifier is "shift" or "ctrl" or "alt" or "none") Modifier = modifier;
        DictionaryPath = c.GetValue("lookup", "dictionary", DictionaryPath).AsString();
        AnkiConfig = c.GetValue("anki", "memento_config", AnkiConfig).AsString();
        RecursiveDeck = c.GetValue("anki", "recursive_deck", RecursiveDeck).AsString();
        GameDeck = c.GetValue("anki", "game_deck", "").AsString();
        RecursiveLookups = c.GetValue("lookup", "recursive", true).AsBool();
        CaptureHistory = c.GetValue("lookup", "capture_history", true).AsBool();
        SceneCacheMiB = Math.Clamp(c.GetValue("lookup", "scene_cache_mib", 128).AsInt32(), 32, 2048);
        FontFamily = c.GetValue("lookup", "font_family", "").AsString().Trim();
        if (FontFamily.Length > 1024) FontFamily = "";
        FontSize = Math.Clamp(c.GetValue("lookup", "font_size", 24).AsInt32(), 12, 72);
    }
    public static bool Active => EnhancedRuntime.Enabled && Enabled;
    public static bool ModifierHeld => Modifier switch
    {
        "ctrl" => Input.IsKeyPressed(Key.Ctrl), "alt" => Input.IsKeyPressed(Key.Alt),
        "none" => true, _ => Input.IsKeyPressed(Key.Shift)
    };
    public static void Update(bool enabled, string modifier, string database, string anki, string deck, bool recursive, bool captures, string gameDeck = "", int sceneCacheMiB = 128, string fontFamily = null, int? fontSize = null)
    {
        Initialize();
        string nextModifier = modifier is "ctrl" or "alt" or "none" ? modifier : "shift";
        string nextDatabase = database.Trim(), nextAnki = anki.Trim(), nextDeck = deck.Trim(), nextGameDeck = gameDeck.Trim();
        int nextCache = Math.Clamp(sceneCacheMiB, 32, 2048);
        string nextFont = fontFamily != null && fontFamily.Trim().Length <= 1024 ? fontFamily.Trim() : FontFamily;
        int nextSize = fontSize.HasValue ? Math.Clamp(fontSize.Value, 12, 72) : FontSize;
        // FocusExited/Enter may submit the current values. An unchanged form
        // must not rewrite settings or rebuild every popup's fonts and icons.
        if (Enabled == enabled && Modifier == nextModifier && DictionaryPath == nextDatabase && AnkiConfig == nextAnki &&
            RecursiveDeck == nextDeck && RecursiveLookups == recursive && CaptureHistory == captures && GameDeck == nextGameDeck &&
            SceneCacheMiB == nextCache && FontFamily == nextFont && FontSize == nextSize) return;
        Enabled = enabled; Modifier = nextModifier; DictionaryPath = nextDatabase; AnkiConfig = nextAnki;
        RecursiveDeck = nextDeck; RecursiveLookups = recursive; CaptureHistory = captures;
        GameDeck = nextGameDeck; SceneCacheMiB = nextCache;
        // Optional additions keep every existing caller's font preferences.
        FontFamily = nextFont; FontSize = nextSize;
        using var c = new ConfigFile();
        c.SetValue("lookup", "enabled", Enabled); c.SetValue("lookup", "modifier", Modifier);
        c.SetValue("lookup", "dictionary", DictionaryPath);
        c.SetValue("lookup", "recursive", RecursiveLookups); c.SetValue("lookup", "capture_history", CaptureHistory);
        c.SetValue("lookup", "scene_cache_mib", SceneCacheMiB);
        c.SetValue("lookup", "font_family", FontFamily); c.SetValue("lookup", "font_size", FontSize);
        c.SetValue("anki", "memento_config", AnkiConfig); c.SetValue("anki", "recursive_deck", RecursiveDeck);
        c.SetValue("anki", "game_deck", GameDeck);
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
        if (c.Save(FilePath) != Error.Ok) GD.PushWarning("辞書・Anki の設定を保存できませんでした。");
        Changed?.Invoke();
    }
}
