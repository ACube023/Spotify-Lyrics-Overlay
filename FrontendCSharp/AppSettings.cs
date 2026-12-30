using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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

    public enum GpuRenderPreference
    {
        Auto = 0,            // 自動（由 Windows 決定）
        PowerSaving = 1,     // 省電 / 內顯 (iGPU)
        HighPerformance = 2  // 高效能 / 獨顯 (dGPU)
    }

    public enum LyricScriptMode
    {
        Original = 0,    // 關閉 (原文)
        Traditional = 1, // 繁體
        Simplified = 2   // 简体
    }

    public enum LyricsProviderPreference
    {
        LrclibFirst = 0,
        MusixmatchFirst = 1,
        LrclibOnly = 2,
        MusixmatchOnly = 3,
        NeteaseFirst = 4,
        KugouFirst = 5,
        QqFirst = 6,
        QishuiFirst = 7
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
        public double LiquidGlassThickness { get; set; } = 0.55;
        public double LiquidGlassDistortion { get; set; } = 0.60;
        public double LiquidGlassDispersion { get; set; } = 0.45;
        public bool HighPerfRealtimeMorphRefraction { get; set; } = false;
        public bool FollowDisplayRefreshRate { get; set; } = true;
        public int TargetRefreshRateHz { get; set; } = 60;
        public GpuRenderPreference GpuPreference { get; set; } = GpuRenderPreference.Auto;

        public int GetEffectiveRefreshRateHz()
        {
            if (FollowDisplayRefreshRate)
                return Math.Clamp(Win32AcrylicHelper.GetCurrentDisplayRefreshRateHz(), 30, 240);
            return Math.Clamp(TargetRefreshRateHz <= 0 ? 60 : TargetRefreshRateHz, 30, 240);
        }
        public double PrimaryFontSize { get; set; } = 21.5;
        public double SecondaryFontSize { get; set; } = 15.0;
        public int LyricOffsetMs { get; set; } = 0;
        public double PlainLyricScrollSeconds { get; set; } = 0.0; // 0 = 自動依歌曲長度與句數平均
        public bool EnableLineSlideAnim { get; set; } = true;
        public bool EnableMarqueeScroll { get; set; } = true;
        public LyricScriptMode ScriptMode { get; set; } = LyricScriptMode.Original;
        public LyricAnimationStyle AnimationStyle { get; set; } = LyricAnimationStyle.KaraokeGradient;
        public double WindowCenterX { get; set; } = -1; // -1 = 首次啟動自動依螢幕解析度置於頂部中央
        public double WindowTop { get; set; } = 14.0;
        public string Language { get; set; } = "en";
        public LyricsProviderPreference ProviderPreference { get; set; } = LyricsProviderPreference.LrclibFirst;
        public bool MxmAutoMint { get; set; } = true;
        public string MxmUserToken { get; set; } = "";
        public bool EnableWordSync { get; set; } = true;
        public int WordSyncOffsetMs { get; set; } = 45;
        public string NeteaseCookie { get; set; } = "";
        public string QqCookie { get; set; } = "";
        public string QishuiServiceUrl { get; set; } = "http://127.0.0.1:3300";
        public string QishuiServicePath { get; set; } = "";
        public bool QishuiAutoStart { get; set; } = true;
        public bool AutoInstallQishui { get; set; } = true;
        public string? PinnedSource { get; set; }
        public List<string> SourceOrder { get; set; } = DefaultSourceOrder();
        public List<string> DisabledSources { get; set; } = new();
        public bool FirstRunCheckDone { get; set; } = false;
        public bool EnableStartupSelfCheck { get; set; } = false;
        public Dictionary<string, int> SourceOffsets { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        public static List<string> DefaultSourceOrder() => new()
        {
            "QQ Music",
            "NetEase",
            "Kugou",
            "Qishui",
            "LRCLIB",
            "Musixmatch"
        };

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
                        if (!Enum.IsDefined(loaded.ScriptMode)) loaded.ScriptMode = LyricScriptMode.Original;
                        if (!Enum.IsDefined(loaded.GpuPreference)) loaded.GpuPreference = GpuRenderPreference.Auto;
                        loaded.MxmUserToken = (loaded.MxmUserToken ?? "").Trim();
                        loaded.WordSyncOffsetMs = Math.Clamp(loaded.WordSyncOffsetMs, 0, 400);
                        loaded.NeteaseCookie = (loaded.NeteaseCookie ?? "").Trim();
                        loaded.QqCookie = (loaded.QqCookie ?? "").Trim();
                        loaded.QishuiServiceUrl = string.IsNullOrWhiteSpace(loaded.QishuiServiceUrl)
                            ? "http://127.0.0.1:3300"
                            : loaded.QishuiServiceUrl.Trim();
                        loaded.QishuiServicePath = (loaded.QishuiServicePath ?? "").Trim();
                        loaded.PinnedSource = string.IsNullOrWhiteSpace(loaded.PinnedSource) ? null : loaded.PinnedSource.Trim();
                        var canonical = DefaultSourceOrder();
                        var mergedOrder = new List<string>();
                        if (loaded.SourceOrder != null)
                        {
                            foreach (var s in loaded.SourceOrder)
                            {
                                var match = canonical.Find(c => string.Equals(c, s?.Trim(), StringComparison.OrdinalIgnoreCase));
                                if (match != null && !mergedOrder.Contains(match))
                                    mergedOrder.Add(match);
                            }
                        }
                        foreach (var c in canonical)
                        {
                            if (!mergedOrder.Contains(c))
                                mergedOrder.Add(c);
                        }
                        loaded.SourceOrder = mergedOrder;
                        loaded.DisabledSources = loaded.DisabledSources != null
                            ? loaded.DisabledSources
                                .Where(s => !string.IsNullOrWhiteSpace(s))
                                .Select(s => s.Trim())
                                .Distinct(StringComparer.OrdinalIgnoreCase)
                                .ToList()
                            : new List<string>();
                        loaded.SourceOffsets = loaded.SourceOffsets != null
                            ? new Dictionary<string, int>(loaded.SourceOffsets, StringComparer.OrdinalIgnoreCase)
                            : new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                        loaded.PlainLyricScrollSeconds = Math.Clamp(loaded.PlainLyricScrollSeconds, 0.0, 600.0);
                        loaded.LiquidGlassHighlight = Math.Clamp(loaded.LiquidGlassHighlight, 0.0, 1.0);
                        loaded.LiquidGlassThickness = Math.Clamp(loaded.LiquidGlassThickness, 0.0, 1.0);
                        loaded.LiquidGlassDistortion = Math.Clamp(loaded.LiquidGlassDistortion, 0.0, 1.0);
                        loaded.LiquidGlassDispersion = Math.Clamp(loaded.LiquidGlassDispersion, 0.0, 1.0);
                        loaded.TargetRefreshRateHz = Math.Clamp(loaded.TargetRefreshRateHz <= 0 ? 60 : loaded.TargetRefreshRateHz, 30, 240);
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
