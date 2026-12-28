using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SpotifyLyricsIsland
{
    public enum LyricAnimationStyle
    {
        KaraokeGradient = 0, // 漸層
        GlowPulse = 1,       // 呼吸燈
        ClassicClean = 2     // 高亮
    }

    public enum LyricDisplayMode
    {
        SingleLine = 0, // 單行
        TwoLine = 1,    // 雙行
        MultiLine = 2   // 多行
    }

    public enum BackdropMaterialStyle
    {
        LiquidGlass = 0, // 液態玻璃 (預設)
        Acrylic = 1      // 壓克力
    }

    public enum LyricsProviderPreference
    {
        LrclibFirst = 0,
        MusixmatchFirst = 1,
        LrclibOnly = 2,
        MusixmatchOnly = 3
    }

    public class AppSettings
    {
        public bool IsIslandMode { get; set; } = true;
        public LyricDisplayMode DisplayMode { get; set; } = LyricDisplayMode.TwoLine;
        public int MultiLineCount { get; set; } = 5;
        public bool AutoAdaptiveWidth { get; set; } = true;
        public double MaxAdaptiveWidth { get; set; } = 780.0;
        public double IslandWidth { get; set; } = 560.0;
        public bool IsLocked { get; set; } = false;
        public BackdropMaterialStyle MaterialStyle { get; set; } = BackdropMaterialStyle.LiquidGlass;
        public double AcrylicTransparency { get; set; } = 0.4;
        public double EdgeBlurRadius { get; set; } = 14.0;
        public double LiquidGlassHighlight { get; set; } = 0.65;
        public double PrimaryFontSize { get; set; } = 21.5;
        public double SecondaryFontSize { get; set; } = 15.0;
        public int LyricOffsetMs { get; set; } = 120;
        public double PlainLyricScrollSeconds { get; set; } = 0.0; // 0 = 自動依歌曲長度與句數平均
        public bool EnableLineSlideAnim { get; set; } = true;
        public bool EnableMarqueeScroll { get; set; } = true;
        public LyricAnimationStyle AnimationStyle { get; set; } = LyricAnimationStyle.KaraokeGradient;
        public double WindowCenterX { get; set; } = 960;
        public double WindowTop { get; set; } = 14.0;
        public string Language { get; set; } = "en";
        public LyricsProviderPreference ProviderPreference { get; set; } = LyricsProviderPreference.LrclibFirst;
        public bool MxmAutoMint { get; set; } = true;
        public string MxmUserToken { get; set; } = "";

        // 相容舊版 config.json 欄位
        public double MultiLineMaxWidth
        {
            get => MaxAdaptiveWidth;
            set => MaxAdaptiveWidth = value;
        }

        public static string ConfigPath
        {
            get
            {
                string localPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.json");
                try
                {
                    if (Directory.Exists(AppDomain.CurrentDomain.BaseDirectory)) return localPath;
                }
                catch { }
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "SpotifyLyricsIsland", "config.json");
            }
        }

        private static readonly JsonSerializerOptions JsonOpts = new()
        {
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() }
        };

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(ConfigPath))
                {
                    string json = File.ReadAllText(ConfigPath);
                    var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOpts);
                    if (loaded != null)
                    {
                        loaded.Language = loaded.Language is "en" or "zh" ? loaded.Language : "en";
                        if (!Enum.IsDefined(loaded.ProviderPreference)) loaded.ProviderPreference = LyricsProviderPreference.LrclibFirst;
                        loaded.MxmUserToken = (loaded.MxmUserToken ?? "").Trim();
                        loaded.PlainLyricScrollSeconds = Math.Clamp(loaded.PlainLyricScrollSeconds, 0.0, 600.0);
                        loaded.LiquidGlassHighlight = Math.Clamp(loaded.LiquidGlassHighlight, 0.0, 1.0);
                        return loaded;
                    }
                }
            }
            catch { }

            var defaults = new AppSettings();
            defaults.Save();
            return defaults;
        }

        public void Save()
        {
            try
            {
                string? dir = Path.GetDirectoryName(ConfigPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string json = JsonSerializer.Serialize(this, JsonOpts);
                File.WriteAllText(ConfigPath, json);
            }
            catch { }
        }
    }
}
