using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using Point = System.Windows.Point;
using Color = System.Windows.Media.Color;
using Path = System.IO.Path;

namespace SpotifyLyricsIsland
{
    public partial class SettingsWindow : Window
    {
        private readonly AppSettings _settings;
        private readonly Action _onSettingsApplied;
        private readonly QishuiServiceInstaller? _qishuiInstaller;
        private bool _isInitializing = true;
        private bool _isExpanded = false;
        private bool _isShowingAnonInBox = false;
        private bool _suppressTokenTextChanged = false;
        private Point _dragStartPoint;
        private string? _dragSourceName;
        private int _dragSourceIndex = -1;
        private bool _isDraggingSourceCard = false;
        private int _currentDropSlot = -1;
        private Border? _activeGlowBar;
        private readonly List<Border> _dropBars = new();
        private readonly List<Border> _sourceCards = new();
        private Popup? _dragGhostPopup;
        private double _dragGhostOffsetX;
        private double _dragGhostOffsetY;

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint { public int X; public int Y; }

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out NativePoint lpPoint);

        private bool IsEn => _settings.Language == "en";

        public SettingsWindow(AppSettings settings, Action onSettingsApplied, QishuiServiceInstaller? qishuiInstaller = null)
        {
            InitializeComponent();
            _settings = settings;
            _onSettingsApplied = onSettingsApplied;
            _qishuiInstaller = qishuiInstaller;

            LoadValuesToUi();
            _isInitializing = false;

            MainCardContentGrid.SizeChanged += (_, e) =>
            {
                MainCardContentClip.Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height);
            };

            Loaded += (_, _) =>
            {
                MainCardContentClip.Rect = new Rect(0, 0, MainCardContentGrid.ActualWidth, MainCardContentGrid.ActualHeight);
                ApplyWindowMaterial();
                PlayOpenAnimation();
            };
        }

        public void SyncExternalState()
        {
            _isInitializing = true;
            LoadValuesToUi();
            _isInitializing = false;
        }

        private void PlayOpenAnimation()
        {
            Opacity = 0;
            BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)));
            var scaleAnim = new DoubleAnimation(0.94, 1.0, TimeSpan.FromMilliseconds(230))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            WindowScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleAnim);
            WindowScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleAnim);
        }

        private void LoadValuesToUi()
        {
            ChkIslandMode.IsChecked = _settings.IsIslandMode;
            ChkAutoAdaptiveWidth.IsChecked = _settings.AutoAdaptiveWidth;
            ChkLocked.IsChecked = _settings.IsLocked;
            ChkLineSlide.IsChecked = _settings.EnableLineSlideAnim;
            ChkMarquee.IsChecked = _settings.EnableMarqueeScroll;

            RbModeSingle.IsChecked = _settings.DisplayMode == LyricDisplayMode.SingleLine;
            RbModeTwo.IsChecked = _settings.DisplayMode == LyricDisplayMode.TwoLine;
            RbModeMulti.IsChecked = _settings.DisplayMode == LyricDisplayMode.MultiLine;

            RbMatLiquidGlass.IsChecked = _settings.MaterialStyle == BackdropMaterialStyle.LiquidGlass;
            RbMatAcrylic.IsChecked = _settings.MaterialStyle == BackdropMaterialStyle.Acrylic;

            RbGpuAuto.IsChecked = _settings.GpuPreference == GpuRenderPreference.Auto;
            RbGpuIgpu.IsChecked = _settings.GpuPreference == GpuRenderPreference.PowerSaving;
            RbGpuDgpu.IsChecked = _settings.GpuPreference == GpuRenderPreference.HighPerformance;

            SldMultiLines.Value = _settings.MultiLineCount;
            SldFontSize.Value = _settings.PrimaryFontSize;
            SldSecFontSize.Value = _settings.SecondaryFontSize;
            SldTransparency.Value = _settings.AcrylicTransparency;
            SldBlur.Value = _settings.EdgeBlurRadius;
            SldGlassHighlight.Value = _settings.LiquidGlassHighlight;
            SldGlassThickness.Value = _settings.LiquidGlassThickness;
            SldGlassDistortion.Value = _settings.LiquidGlassDistortion;
            SldGlassDispersion.Value = _settings.LiquidGlassDispersion;
            ChkHighPerfMorphRefraction.IsChecked = _settings.HighPerfRealtimeMorphRefraction;
            ChkFollowRefreshRate.IsChecked = _settings.FollowDisplayRefreshRate;
            int initHz = Math.Clamp(_settings.TargetRefreshRateHz <= 0 ? Win32AcrylicHelper.GetCurrentDisplayRefreshRateHz() : _settings.TargetRefreshRateHz, 30, 240);
            SldRefreshRateHz.Value = initHz;
            TxtRefreshRateHz.Text = initHz.ToString();
            ManualRefreshRatePanel.Visibility = _settings.FollowDisplayRefreshRate ? Visibility.Collapsed : Visibility.Visible;
            SldWidth.Value = _settings.IslandWidth;
            SldMultiMaxWidth.Value = _settings.MaxAdaptiveWidth;
            SldOffset.Value = _settings.LyricOffsetMs;
            SldPlainScrollSec.Value = _settings.PlainLyricScrollSeconds;

            RbAnimKaraoke.IsChecked = _settings.AnimationStyle == LyricAnimationStyle.KaraokeGradient;
            RbAnimGlow.IsChecked = _settings.AnimationStyle == LyricAnimationStyle.GlowPulse;
            RbAnimClassic.IsChecked = _settings.AnimationStyle == LyricAnimationStyle.ClassicClean;

            RbLangZh.IsChecked = _settings.Language != "en";
            RbLangEn.IsChecked = _settings.Language == "en";

            ChkStartupSelfCheck.IsChecked = _settings.EnableStartupSelfCheck;
            ChkScriptConvert.IsChecked = _settings.ScriptMode != LyricScriptMode.Original;
            RbScriptTrad.IsChecked = _settings.ScriptMode != LyricScriptMode.Simplified;
            RbScriptSimp.IsChecked = _settings.ScriptMode == LyricScriptMode.Simplified;
            ScriptModePanel.Visibility = _settings.ScriptMode != LyricScriptMode.Original
                ? Visibility.Visible : Visibility.Collapsed;
            RebuildSourceOrderCards(animateMovedSource: null);

            ChkEnableWordSync.IsChecked = _settings.EnableWordSync;
            SldWordOffset.Value = _settings.WordSyncOffsetMs;
            TxtNeteaseCookie.Text = _settings.NeteaseCookie;
            TxtQqCookie.Text = _settings.QqCookie;
            TxtQishuiUrl.Text = _settings.QishuiServiceUrl;
            TxtQishuiPath.Text = _settings.QishuiServicePath;
            ChkQishuiAutoStart.IsChecked = _settings.QishuiAutoStart;

            ChkMxmAutoMint.IsChecked = _settings.MxmAutoMint;
            TxtMxmToken.Text = _settings.MxmUserToken;
            UpdateMxmTokenStatus();

            MultiLineCountPanel.Visibility = _settings.DisplayMode == LyricDisplayMode.MultiLine
                ? Visibility.Visible : Visibility.Collapsed;
            GlassHighlightPanel.Visibility = _settings.MaterialStyle == BackdropMaterialStyle.LiquidGlass
                ? Visibility.Visible : Visibility.Collapsed;

            ApplyLanguageTexts();
            UpdateLabels();
            ApplyWindowMaterial();
        }

        private void ApplyWindowMaterial()
        {
            if (MainCard == null) return;
            bool isGlass = _settings.MaterialStyle == BackdropMaterialStyle.LiquidGlass;
            double trans = Math.Clamp(_settings.AcrylicTransparency, 0.05, 0.96);

            if (isGlass)
            {
                double hi = Math.Clamp(_settings.LiquidGlassHighlight, 0.0, 1.0);
                byte baseTop = (byte)Math.Clamp((int)Math.Round((1.0 - trans) * 145 + 26), 36, 200);
                byte baseBot = (byte)Math.Clamp((int)Math.Round((1.0 - trans) * 170 + 24), 34, 215);

                var bg = new LinearGradientBrush
                {
                    StartPoint = new Point(0.0, 0.0),
                    EndPoint = new Point(1.0, 1.0)
                };
                bg.GradientStops.Add(new GradientStop(Color.FromArgb(baseTop, 0x1D, 0x21, 0x2C), 0.0));
                bg.GradientStops.Add(new GradientStop(Color.FromArgb(baseBot, 0x0E, 0x10, 0x17), 1.0));
                MainCard.Background = bg;

                byte rimTop = (byte)Math.Clamp((int)Math.Round(95 + hi * 115), 55, 225);
                byte rimBot = (byte)Math.Clamp((int)Math.Round(45 + hi * 75), 28, 155);
                var border = new LinearGradientBrush
                {
                    StartPoint = new Point(0.0, 0.0),
                    EndPoint = new Point(1.0, 1.0)
                };
                border.GradientStops.Add(new GradientStop(Color.FromArgb(rimTop, 255, 252, 255), 0.0));
                border.GradientStops.Add(new GradientStop(Color.FromArgb(24, 220, 235, 255), 0.52));
                border.GradientStops.Add(new GradientStop(Color.FromArgb(rimBot, 198, 226, 255), 1.0));
                MainCard.BorderBrush = border;

                SettingsGlassSpecular.Visibility = Visibility.Visible;
                SettingsGlassSpecular.Opacity = 0.35 + hi * 0.65;
                SettingsGlassRefractionImage.Visibility = Visibility.Visible;
                StartSettingsGlassRefraction();
            }
            else
            {
                StopSettingsGlassRefraction();
                byte alpha = (byte)Math.Clamp((int)Math.Round((1.0 - trans * 0.55) * 245), 120, 248);
                MainCard.Background = new SolidColorBrush(Color.FromArgb(alpha, 0x12, 0x12, 0x16));
                MainCard.BorderBrush = new SolidColorBrush(Color.FromArgb(0x28, 255, 255, 255));
                SettingsGlassSpecular.Visibility = Visibility.Collapsed;
                SettingsGlassRefractionImage.Visibility = Visibility.Collapsed;
            }
        }

        private readonly LiquidGlassRefraction _settingsRefraction = new();
        private System.Windows.Threading.DispatcherTimer? _settingsRefractionTimer;
        private bool _settingsRefractionHooked;

        private void StartSettingsGlassRefraction()
        {
            if (!_settingsRefractionHooked)
            {
                _settingsRefractionHooked = true;
                LocationChanged += (_, _) => UpdateSettingsGlassRefractionFrame();
                Closed += (_, _) =>
                {
                    _settingsRefractionTimer?.Stop();
                    _settingsRefraction.Dispose();
                };
            }

            if (_settingsRefractionTimer == null)
            {
                _settingsRefractionTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Render)
                {
                    Interval = TimeSpan.FromMilliseconds(24)
                };
                _settingsRefractionTimer.Tick += (_, _) => UpdateSettingsGlassRefractionFrame();
            }
            _settingsRefraction.SetEnabled(this, true);
            _settingsRefractionTimer.Start();
            UpdateSettingsGlassRefractionFrame();
        }

        private void StopSettingsGlassRefraction()
        {
            _settingsRefractionTimer?.Stop();
            _settingsRefraction.SetEnabled(this, false);
            SettingsGlassRefractionImage.Source = null;
        }

        private void UpdateSettingsGlassRefractionFrame()
        {
            if (_settings.MaterialStyle != BackdropMaterialStyle.LiquidGlass) return;
            if (!IsLoaded || Visibility != Visibility.Visible || WindowState == WindowState.Minimized) return;

            if (_settingsRefraction.Update(
                this,
                cornerRadiusDip: 20.0,
                _settings.LiquidGlassHighlight,
                _settings.LiquidGlassThickness,
                _settings.LiquidGlassDistortion,
                _settings.LiquidGlassDispersion,
                Math.Clamp(_settings.EdgeBlurRadius / 24.0, 0.0, 1.0),
                insetDip: 24.0,
                darkTint: true))
            {
                if (!ReferenceEquals(SettingsGlassRefractionImage.Source, _settingsRefraction.Output))
                    SettingsGlassRefractionImage.Source = _settingsRefraction.Output;
            }
        }

        private void ApplyLanguageTexts()
        {
            if (IsEn)
            {
                Title = "Settings · Spotify Lyrics Overlay";
                TxtHeaderTitle.Text = "Appearance & Animation";
                BtnMacClose.ToolTip = "Close";
                BtnMacMinimize.ToolTip = "Minimize";
                BtnMacZoom.ToolTip = "Toggle Size";

                SecDisplayHeader.Text = "Display Mode & Interaction";
                LblIslandTitle.Text = "Dynamic Island";
                LblIslandSub.Text = "Turn off for transparent floating plain lyrics";
                LblDisplayModeTitle.Text = "Lyrics Display Mode";
                LblDisplayModeSub.Text = "Switch Single / Two / Multi line layout";
                RbModeSingle.Content = "Single";
                RbModeTwo.Content = "Two";
                RbModeMulti.Content = "Multi";
                LblMultiLinesTitle.Text = "Multi-Line Row Count";
                LblLockedTitle.Text = "Click-Through Lock (Ctrl+Alt+L)";
                LblLockedSub.Text = "Saved to config.json for next startup";

                SecGlassHeader.Text = "Adaptive Width & Liquid Glass / Acrylic";
                LblMaterialTitle.Text = "Window & Island Material";
                RbMatLiquidGlass.Content = "Liquid Glass";
                RbMatAcrylic.Content = "Acrylic";
                LblGlassHighlightTitle.Text = "Liquid Glass Refraction Highlight";
                LblGlassThicknessTitle.Text = "Glass Thickness";
                LblGlassDistortionTitle.Text = "Edge Distortion";
                LblGlassDispersionTitle.Text = "Chromatic Dispersion";
                LblHighPerfMorphTitle.Text = "Real-Time Morph Refraction (High Perf)";
                LblHighPerfMorphSub.Text = "Default OFF (low CPU, avoids stretched artifacts); ON recalculates refraction every morph frame";
                LblFollowRefreshTitle.Text = "Follow Display Refresh Rate";
                LblFollowRefreshSub.Text = $"Detected monitor: {Win32AcrylicHelper.GetCurrentDisplayRefreshRateHz()} Hz";
                LblRefreshRateTitle.Text = "Target Refresh Rate (30–240 Hz)";
                var gpusEn = GpuPreferenceHelper.GetInstalledGpuNames();
                LblGpuPrefTitle.Text = "GPU Rendering Preference (restart required)";
                LblGpuPrefSub.Text = gpusEn.Count > 0
                    ? $"Detected: {string.Join(" · ", gpusEn)}"
                    : "Default Auto; choose Power Saving (iGPU) or High Performance (dGPU)";
                RbGpuAuto.Content = "Auto";
                RbGpuIgpu.Content = "iGPU";
                RbGpuDgpu.Content = "dGPU";
                LblAdaptiveTitle.Text = "Real-Time Adaptive Width";
                LblAdaptiveSub.Text = "Applies to both Dynamic Island & plain lyrics full-line mode";
                LblMaxAdaptiveTitle.Text = "Max Adaptive Width";
                LblFixedWidthTitle.Text = "Fixed Width (when Adaptive is off)";
                LblFontTitle.Text = "Primary Lyric Font Size";
                LblSecFontTitle.Text = "Secondary / Context Font Size";
                LblTransparencyTitle.Text = "Background Transparency";
                LblBlurTitle.Text = "Edge Glow Rim Intensity";

                SecAnimHeader.Text = "Progress & Transition Animations";
                LblAnimStyleTitle.Text = "Active Line Progress Style";
                RbAnimKaraoke.Content = "Gradient";
                RbAnimGlow.Content = "Breathing";
                RbAnimClassic.Content = "Highlight";
                LblLineSlideTitle.Text = "Line Slide Transition";
                LblLineSlideSub.Text = "Smooth vertical slide & fade between lines";
                LblMarqueeTitle.Text = "Long Lyric Marquee Scroll";
                LblMarqueeSub.Text = "Scroll smoothly when a line exceeds max width";
                LblScriptTitle.Text = "Chinese Script Conversion";
                LblScriptSub.Text = "Off by default; auto-convert lyrics to Traditional or Simplified";
                RbScriptTrad.Content = "繁體 (Traditional)";
                RbScriptSimp.Content = "简体 (Simplified)";
                LblOffsetTitle.Text = "Lyric Timing Offset";
                LblPlainScrollTitle.Text = "Unsynced Lyrics Scroll Duration (0 = Auto)";

                LblLanguageTitle.Text = "Language / 語言";
                LblLanguageSub.Text = "Switch Settings UI and tray menu language";
                BtnReset.Content = "Reset Defaults";
                BtnOpenConfig.Content = "Open config.json";

                SecSourceHeader.Text = "Lyrics Source Order";
                LblProviderTitle.Text = "Drag to reorder, click icon to disable";
                LblProviderSub.Text = "Glowing edge shows where dropped module will land";
                LblSelfCheckTitle.Text = "Silent Startup Self-Check";
                LblSelfCheckSub.Text = "Off by default; checks missing files on every launch";
                TxtRepairBtn.Text = "Check & Repair Environment";
                ExpAdvancedSources.Header = "Advanced (Optional)";
                LblWordSyncTitle.Text = "Word-by-Word Lyrics";
                LblWordSyncSub.Text = "Advance gradient smoothly per word when supported";
                LblWordOffsetTitle.Text = "Word Sync Offset";
                LblNeteaseCookieTitle.Text = "NetEase Cookie (auto-minted if empty)";
                LblQqCookieTitle.Text = "QQ Music Cookie (auto-fetched on 403)";
                LblQishuiUrlTitle.Text = "Qishui Local Service URL";
                LblQishuiPathTitle.Text = "Qishui Folder (auto-installed if empty)";
                BtnBrowseQishui.Content = "Browse";
                LblQishuiAutoStartTitle.Text = "Auto-start & Self-heal Qishui Service";
                LblQishuiAutoStartSub.Text = "Auto-downloads and picks a free port if missing";
                LblMxmAutoMintTitle.Text = "Auto-request anonymous token";
                LblMxmAutoMintSub.Text = "Silently falls through on failure";
                LblMxmTokenTitle.Text = "Musixmatch user token";
                BtnMxmFetchAnon.Content = "Get anonymous token";
                BtnMxmClearToken.Content = "Clear";
                UpdateMxmTokenStatus();

                BtnDone.Content = "Done";
            }
            else
            {
                Title = "設定 · Spotify Lyrics Overlay";
                TxtHeaderTitle.Text = "外觀與動畫設定";
                BtnMacClose.ToolTip = "關閉設定";
                BtnMacMinimize.ToolTip = "最小化";
                BtnMacZoom.ToolTip = "切換視窗大小";

                SecDisplayHeader.Text = "顯示模式與互動狀態";
                LblIslandTitle.Text = "靈動島";
                LblIslandSub.Text = "關閉後切換為無背景懸浮純歌詞";
                LblDisplayModeTitle.Text = "歌詞顯示模式";
                LblDisplayModeSub.Text = "切換 單行 / 雙行 / 多行 顯示版面";
                RbModeSingle.Content = "單行";
                RbModeTwo.Content = "雙行";
                RbModeMulti.Content = "多行";
                LblMultiLinesTitle.Text = "多行顯示行數";
                LblLockedTitle.Text = "鎖定滑鼠穿透 (Ctrl+Alt+L)";
                LblLockedSub.Text = "狀態將寫入 config.json，下次啟動自動套用";

                SecGlassHeader.Text = "自適應寬度與液態玻璃 / 壓克力材質";
                LblMaterialTitle.Text = "視窗與靈動島材質";
                RbMatLiquidGlass.Content = "液態玻璃";
                RbMatAcrylic.Content = "壓克力";
                LblGlassHighlightTitle.Text = "液態玻璃折射高光強度";
                LblGlassThicknessTitle.Text = "玻璃厚度";
                LblGlassDistortionTitle.Text = "邊緣扭曲強度";
                LblGlassDispersionTitle.Text = "色散強度";
                LblHighPerfMorphTitle.Text = "高效能即時形變折射";
                LblHighPerfMorphSub.Text = "預設關閉（省效能且不拉扯變形）；開啟後形變中仍逐幀即時運算";
                LblFollowRefreshTitle.Text = "跟隨即時螢幕刷新率";
                LblFollowRefreshSub.Text = $"偵測到目前螢幕：{Win32AcrylicHelper.GetCurrentDisplayRefreshRateHz()} Hz";
                LblRefreshRateTitle.Text = "目標更新率 (30–240 Hz)";
                var gpusZh = GpuPreferenceHelper.GetInstalledGpuNames();
                LblGpuPrefTitle.Text = "指定 GPU 渲染（重啟後生效）";
                LblGpuPrefSub.Text = gpusZh.Count > 0
                    ? $"偵測到：{string.Join(" · ", gpusZh)}"
                    : "預設自動；筆電用戶可指定內顯（省電）或獨顯（高效能）";
                RbGpuAuto.Content = "自動";
                RbGpuIgpu.Content = "內顯";
                RbGpuDgpu.Content = "獨顯";
                LblAdaptiveTitle.Text = "依目前顯示歌詞寬度實時調整";
                LblAdaptiveSub.Text = "同時套用於靈動島與純歌詞整行自適應顯示";
                LblMaxAdaptiveTitle.Text = "自適應寬度上限";
                LblFixedWidthTitle.Text = "固定基準寬度（關閉自適應時使用）";
                LblFontTitle.Text = "主歌詞字體大小";
                LblSecFontTitle.Text = "副歌詞 / 上下行字體大小";
                LblTransparencyTitle.Text = "背景通透度";
                LblBlurTitle.Text = "邊緣內柔光邊框強度";

                SecAnimHeader.Text = "歌詞進度與轉場動畫";
                LblAnimStyleTitle.Text = "當前句進度特效";
                RbAnimKaraoke.Content = "漸層";
                RbAnimGlow.Content = "呼吸燈";
                RbAnimClassic.Content = "高亮";
                LblLineSlideTitle.Text = "換行交錯滑動動畫";
                LblLineSlideSub.Text = "舊句上浮淡出、新句平滑升起";
                LblMarqueeTitle.Text = "超長歌詞自動橫向滾動";
                LblMarqueeSub.Text = "當單句歌詞超出寬度上限時完整平滑捲動";
                LblScriptTitle.Text = "簡繁體自動轉換";
                LblScriptSub.Text = "預設關閉；開啟後可選擇自動轉換為繁體或简体";
                RbScriptTrad.Content = "繁體";
                RbScriptSimp.Content = "简体";
                LblOffsetTitle.Text = "歌詞時間軸偏移微調";
                LblPlainScrollTitle.Text = "純歌詞滾動時間（0 = 自動依歌長）";

                LblLanguageTitle.Text = "語言 / Language";
                LblLanguageSub.Text = "切換介面與系統匣顯示語言";
                BtnReset.Content = "重置預設值";
                BtnOpenConfig.Content = "開啟 config.json";

                SecSourceHeader.Text = "歌詞來源順序";
                LblProviderTitle.Text = "來源順序（上下拖曳排序，點擊圖示禁用）";
                LblProviderSub.Text = "放開時會依發光邊緣插入上方或下方；禁用後將自動跳過";
                LblSelfCheckTitle.Text = "啟動時靜默自檢";
                LblSelfCheckSub.Text = "預設關閉；開啟後每次啟動靜默檢查缺少的檔案";
                TxtRepairBtn.Text = "環境檢查與一鍵修復";
                ExpAdvancedSources.Header = "進階（選填）";
                LblWordSyncTitle.Text = "啟用逐字歌詞";
                LblWordSyncSub.Text = "來源提供逐字時間軸時精準推進漸層";
                LblWordOffsetTitle.Text = "逐字時間偏移";
                LblNeteaseCookieTitle.Text = "網易雲 Cookie（選填，留空則自動申請匿名憑證）";
                LblQqCookieTitle.Text = "QQ 音樂 Cookie（選填，403 時自動補撈）";
                LblQishuiUrlTitle.Text = "汽水本機服務位址";
                LblQishuiPathTitle.Text = "汽水服務資料夾（含 app.js，留空自動搜尋安裝）";
                BtnBrowseQishui.Content = "瀏覽";
                LblQishuiAutoStartTitle.Text = "自動啟動並修復汽水本機服務";
                LblQishuiAutoStartSub.Text = "找不到時自動下載安裝並自動挑選可用埠";
                LblMxmAutoMintTitle.Text = "無權杖時自動申請匿名權杖";
                LblMxmAutoMintSub.Text = "失敗時靜默跳過來源，不影響播放";
                LblMxmTokenTitle.Text = "Musixmatch 使用者權杖";
                BtnMxmFetchAnon.Content = "取得匿名權杖";
                BtnMxmClearToken.Content = "清除";
                UpdateMxmTokenStatus();

                BtnDone.Content = "完成";
            }
        }

        private void UpdateLabels()
        {
            LblMultiLinesVal.Text = IsEn ? $"{(int)Math.Round(SldMultiLines.Value)} lines" : $"{(int)Math.Round(SldMultiLines.Value)} 行";
            LblFontVal.Text = $"{SldFontSize.Value:F1} pt";
            LblSecFontVal.Text = $"{SldSecFontSize.Value:F1} pt";
            LblTransparencyVal.Text = IsEn
                ? $"{(int)Math.Round(SldTransparency.Value * 100)}%"
                : $"{(int)Math.Round(SldTransparency.Value * 100)}% 透明";
            LblBlurVal.Text = $"{(int)Math.Round(SldBlur.Value)} px";
            LblGlassHighlightVal.Text = $"{(int)Math.Round(SldGlassHighlight.Value * 100)}%";
            LblGlassThicknessVal.Text = $"{(int)Math.Round(SldGlassThickness.Value * 100)}%";
            LblGlassDistortionVal.Text = $"{(int)Math.Round(SldGlassDistortion.Value * 100)}%";
            LblGlassDispersionVal.Text = $"{(int)Math.Round(SldGlassDispersion.Value * 100)}%";
            if (TxtRefreshRateHz != null && !TxtRefreshRateHz.IsFocused)
            {
                TxtRefreshRateHz.Text = ((int)Math.Round(SldRefreshRateHz.Value)).ToString();
            }
            LblWidthVal.Text = $"{(int)Math.Round(SldWidth.Value)} px";
            LblMultiMaxWidthVal.Text = $"{(int)Math.Round(SldMultiMaxWidth.Value)} px";
            int off = (int)Math.Round(SldOffset.Value);
            LblOffsetVal.Text = off >= 0 ? $"+{off} ms" : $"{off} ms";
            LblWordOffsetVal.Text = $"{(int)Math.Round(SldWordOffset.Value)} ms";

            int plainSec = (int)Math.Round(SldPlainScrollSec.Value);
            LblPlainScrollVal.Text = plainSec <= 0
                ? (IsEn ? "Auto" : "自動")
                : $"{plainSec} s";
        }

        private void Setting_Changed(object sender, RoutedEventArgs e)
        {
            if (_isInitializing) return;
            _settings.IsIslandMode = ChkIslandMode.IsChecked == true;
            _settings.AutoAdaptiveWidth = ChkAutoAdaptiveWidth.IsChecked == true;
            _settings.IsLocked = ChkLocked.IsChecked == true;
            _settings.EnableLineSlideAnim = ChkLineSlide.IsChecked == true;
            _settings.EnableMarqueeScroll = ChkMarquee.IsChecked == true;
            _settings.EnableWordSync = ChkEnableWordSync.IsChecked == true;
            _settings.QishuiAutoStart = ChkQishuiAutoStart.IsChecked == true;
            _settings.EnableStartupSelfCheck = ChkStartupSelfCheck.IsChecked == true;
            _settings.HighPerfRealtimeMorphRefraction = ChkHighPerfMorphRefraction.IsChecked == true;
            _settings.FollowDisplayRefreshRate = ChkFollowRefreshRate.IsChecked == true;
            if (ManualRefreshRatePanel != null)
                ManualRefreshRatePanel.Visibility = _settings.FollowDisplayRefreshRate ? Visibility.Collapsed : Visibility.Visible;
            _settings.MxmAutoMint = ChkMxmAutoMint.IsChecked == true;
            _settings.Save();
            UpdateMxmTokenStatus();
            _onSettingsApplied?.Invoke();
        }

        private void DisplayMode_Changed(object sender, RoutedEventArgs e)
        {
            if (_isInitializing) return;
            if (RbModeSingle.IsChecked == true) _settings.DisplayMode = LyricDisplayMode.SingleLine;
            else if (RbModeTwo.IsChecked == true) _settings.DisplayMode = LyricDisplayMode.TwoLine;
            else _settings.DisplayMode = LyricDisplayMode.MultiLine;

            MultiLineCountPanel.Visibility = _settings.DisplayMode == LyricDisplayMode.MultiLine
                ? Visibility.Visible : Visibility.Collapsed;

            _settings.Save();
            _onSettingsApplied?.Invoke();
        }

        private void TxtRefreshRateHz_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter)
            {
                CommitRefreshRateInput();
                System.Windows.Input.Keyboard.ClearFocus();
            }
        }

        private void TxtRefreshRateHz_Commit(object sender, RoutedEventArgs e)
        {
            CommitRefreshRateInput();
        }

        private void CommitRefreshRateInput()
        {
            if (_isInitializing) return;
            string raw = (TxtRefreshRateHz.Text ?? "").Trim();
            int detected = Math.Clamp(Win32AcrylicHelper.GetCurrentDisplayRefreshRateHz(), 30, 240);

            if (!int.TryParse(raw, out int parsed))
            {
                parsed = (int)Math.Round(SldRefreshRateHz.Value);
                if (parsed < 30 || parsed > 240) parsed = detected;
            }
            parsed = Math.Clamp(parsed, 30, 240);

            _isInitializing = true;
            TxtRefreshRateHz.Text = parsed.ToString();
            SldRefreshRateHz.Value = parsed;
            _isInitializing = false;

            _settings.TargetRefreshRateHz = parsed;
            _settings.Save();
            _onSettingsApplied?.Invoke();
        }

        private void GpuPreference_Changed(object sender, RoutedEventArgs e)
        {
            if (_isInitializing) return;
            _settings.GpuPreference = RbGpuIgpu.IsChecked == true
                ? GpuRenderPreference.PowerSaving
                : RbGpuDgpu.IsChecked == true
                    ? GpuRenderPreference.HighPerformance
                    : GpuRenderPreference.Auto;
            GpuPreferenceHelper.Apply(_settings.GpuPreference);
            _settings.Save();
        }

        private void MaterialStyle_Changed(object sender, RoutedEventArgs e)
        {
            if (_isInitializing) return;
            _settings.MaterialStyle = RbMatLiquidGlass.IsChecked == true
                ? BackdropMaterialStyle.LiquidGlass
                : BackdropMaterialStyle.Acrylic;

            GlassHighlightPanel.Visibility = _settings.MaterialStyle == BackdropMaterialStyle.LiquidGlass
                ? Visibility.Visible : Visibility.Collapsed;

            ApplyWindowMaterial();
            _settings.Save();
            _onSettingsApplied?.Invoke();
        }

        private void AnimStyle_Changed(object sender, RoutedEventArgs e)
        {
            if (_isInitializing) return;
            if (RbAnimKaraoke.IsChecked == true) _settings.AnimationStyle = LyricAnimationStyle.KaraokeGradient;
            else if (RbAnimGlow.IsChecked == true) _settings.AnimationStyle = LyricAnimationStyle.GlowPulse;
            else _settings.AnimationStyle = LyricAnimationStyle.ClassicClean;

            _settings.Save();
            _onSettingsApplied?.Invoke();
        }

        private void ScriptConvert_Changed(object sender, RoutedEventArgs e)
        {
            if (_isInitializing) return;
            bool enabled = ChkScriptConvert.IsChecked == true;
            ScriptModePanel.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
            if (!enabled)
            {
                _settings.ScriptMode = LyricScriptMode.Original;
            }
            else
            {
                _settings.ScriptMode = RbScriptSimp.IsChecked == true
                    ? LyricScriptMode.Simplified
                    : LyricScriptMode.Traditional;
            }
            _settings.Save();
            _onSettingsApplied?.Invoke();
        }

        private void ScriptMode_Changed(object sender, RoutedEventArgs e)
        {
            if (_isInitializing || ChkScriptConvert.IsChecked != true) return;
            _settings.ScriptMode = RbScriptSimp.IsChecked == true
                ? LyricScriptMode.Simplified
                : LyricScriptMode.Traditional;
            _settings.Save();
            _onSettingsApplied?.Invoke();
        }

        private void Language_Changed(object sender, RoutedEventArgs e)
        {
            if (_isInitializing) return;
            _settings.Language = RbLangEn.IsChecked == true ? "en" : "zh";
            ApplyLanguageTexts();
            UpdateLabels();
            _settings.Save();
            _onSettingsApplied?.Invoke();
        }

        private void RebuildSourceOrderCards(string? animateMovedSource, int moveDir = 0)
        {
            if (SourceOrderPanel == null) return;
            SourceOrderPanel.Children.Clear();
            _dropBars.Clear();
            _sourceCards.Clear();
            ClearActiveGlow();

            if (_settings.SourceOrder == null || _settings.SourceOrder.Count == 0)
                _settings.SourceOrder = AppSettings.DefaultSourceOrder();

            var disabledSet = new HashSet<string>(
                _settings.DisabledSources ?? new List<string>(),
                StringComparer.OrdinalIgnoreCase);

            // 每個間隙只有單一條光條：共 N+1 條（0 在最上方、N 在最下方）
            var topMostBar = CreateDropEdgeBar();
            _dropBars.Add(topMostBar);
            SourceOrderPanel.Children.Add(topMostBar);

            for (int i = 0; i < _settings.SourceOrder.Count; i++)
            {
                string src = _settings.SourceOrder[i];
                bool isDisabled = disabledSet.Contains(src);
                var card = CreateSourceModuleCard(src, i, isDisabled);
                _sourceCards.Add(card);
                SourceOrderPanel.Children.Add(card);

                var belowBar = CreateDropEdgeBar();
                _dropBars.Add(belowBar);
                SourceOrderPanel.Children.Add(belowBar);

                if (animateMovedSource != null && string.Equals(src, animateMovedSource, StringComparison.OrdinalIgnoreCase))
                {
                    var tt = new TranslateTransform(0, moveDir >= 0 ? -12 : 12);
                    card.RenderTransform = tt;
                    card.Opacity = 0.5;
                    tt.BeginAnimation(TranslateTransform.YProperty,
                        new DoubleAnimation(tt.Y, 0, TimeSpan.FromMilliseconds(220))
                        {
                            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                        });
                    card.BeginAnimation(OpacityProperty, new DoubleAnimation(0.5, isDisabled ? 0.52 : 1.0, TimeSpan.FromMilliseconds(200)));
                }
            }

            SourceOrderPanel.Background = System.Windows.Media.Brushes.Transparent;
        }

        private int ComputeInsertSlot(Point panelPos)
        {
            for (int i = 0; i < _sourceCards.Count; i++)
            {
                var card = _sourceCards[i];
                Point topLeft = card.TranslatePoint(new Point(0, 0), SourceOrderPanel);
                double midY = topLeft.Y + card.ActualHeight / 2.0;
                if (panelPos.Y < midY)
                    return i;
            }
            return _sourceCards.Count;
        }

        private void UpdateDragGhostPosition()
        {
            if (_dragGhostPopup == null || !_dragGhostPopup.IsOpen) return;
            if (!GetCursorPos(out var pt)) return;
            var source = PresentationSource.FromVisual(this);
            double scaleX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double scaleY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
            _dragGhostPopup.HorizontalOffset = pt.X / scaleX - _dragGhostOffsetX;
            _dragGhostPopup.VerticalOffset = pt.Y / scaleY - _dragGhostOffsetY;
        }

        private Border CreateSourceModuleCard(string sourceName, int index, bool isDisabled)
        {
            int rank = index + 1;
            string displayName = GetSourceDisplayName(sourceName);
            string tagText = GetSourceBadge(sourceName);

            var card = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(isDisabled ? (byte)0x12 : (byte)0x16, isDisabled ? (byte)0x12 : (byte)0x16, isDisabled ? (byte)0x16 : (byte)0x1C)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(isDisabled ? (byte)0x10 : (byte)0x20, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(10, 8, 10, 8),
                Cursor = System.Windows.Input.Cursors.SizeNS,
                Opacity = isDisabled ? 0.52 : 1.0,
                Tag = sourceName
            };

            var grid = BuildCardContent(displayName, rank, tagText, isDisabled, sourceName, includeInteractiveButton: true);
            card.Child = grid;

            void EndDrag(bool commitDrop)
            {
                if (!_isDraggingSourceCard) return;
                _isDraggingSourceCard = false;

                string? moved = _dragSourceName;
                int oldIdx = _dragSourceIndex;
                int slot = _currentDropSlot;

                _dragSourceName = null;
                _dragSourceIndex = -1;
                _currentDropSlot = -1;

                if (_dragGhostPopup != null)
                {
                    _dragGhostPopup.IsOpen = false;
                    _dragGhostPopup = null;
                }

                ClearActiveGlow();

                if (card.IsMouseCaptured)
                    card.ReleaseMouseCapture();

                if (commitDrop && !string.IsNullOrEmpty(moved) && oldIdx >= 0 && slot >= 0 &&
                    slot != oldIdx && slot != oldIdx + 1)
                {
                    string item = _settings.SourceOrder[oldIdx];
                    _settings.SourceOrder.RemoveAt(oldIdx);

                    int insertIdx = slot > oldIdx ? slot - 1 : slot;
                    insertIdx = Math.Clamp(insertIdx, 0, _settings.SourceOrder.Count);

                    _settings.SourceOrder.Insert(insertIdx, item);
                    _settings.PinnedSource = null;
                    _settings.Save();
                    _onSettingsApplied?.Invoke();

                    RebuildSourceOrderCards(animateMovedSource: item, moveDir: insertIdx - oldIdx);
                }
                else
                {
                    card.Opacity = isDisabled ? 0.52 : 1.0;
                }
            }

            card.PreviewMouseLeftButtonDown += (_, e) =>
            {
                if (e.OriginalSource is DependencyObject d && FindAncestor<System.Windows.Controls.Button>(d) != null)
                    return;
                _dragStartPoint = e.GetPosition(this);
                _dragSourceName = sourceName;
                _dragSourceIndex = index;
                _currentDropSlot = -1;
                _isDraggingSourceCard = false;
                Point rel = e.GetPosition(card);
                _dragGhostOffsetX = rel.X;
                _dragGhostOffsetY = rel.Y;
            };

            card.PreviewMouseMove += (_, e) =>
            {
                if (e.LeftButton != MouseButtonState.Pressed || string.IsNullOrEmpty(_dragSourceName) || _dragSourceIndex != index)
                    return;

                if (!_isDraggingSourceCard)
                {
                    Point pos = e.GetPosition(this);
                    Vector diff = _dragStartPoint - pos;
                    if (Math.Abs(diff.X) <= SystemParameters.MinimumHorizontalDragDistance &&
                        Math.Abs(diff.Y) <= SystemParameters.MinimumVerticalDragDistance)
                        return;

                    _isDraggingSourceCard = true;
                    card.Opacity = 0.32;

                    var ghostCard = new Border
                    {
                        Width = card.ActualWidth,
                        Background = new SolidColorBrush(Color.FromRgb(0x22, 0x22, 0x2B)),
                        BorderBrush = new SolidColorBrush(Color.FromArgb(0x9A, 0xFF, 0xFF, 0xFF)),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(11),
                        Padding = new Thickness(10, 8, 10, 8),
                        Opacity = 0.94,
                        Child = BuildCardContent(displayName, rank, tagText, isDisabled, sourceName, includeInteractiveButton: false),
                        Effect = new DropShadowEffect
                        {
                            Color = Colors.Black,
                            BlurRadius = 18,
                            ShadowDepth = 6,
                            Opacity = 0.6
                        }
                    };
                    _dragGhostPopup = new Popup
                    {
                        AllowsTransparency = true,
                        IsHitTestVisible = false,
                        Placement = PlacementMode.Absolute,
                        Child = ghostCard,
                        IsOpen = true
                    };
                    card.CaptureMouse();
                    UpdateDragGhostPosition();
                }

                UpdateDragGhostPosition();

                Point panelPos = e.GetPosition(SourceOrderPanel);
                bool insideX = panelPos.X >= -40 && panelPos.X <= SourceOrderPanel.ActualWidth + 40;
                bool insideY = panelPos.Y >= -30 && panelPos.Y <= SourceOrderPanel.ActualHeight + 30;
                if (!insideX || !insideY)
                {
                    _currentDropSlot = -1;
                    ClearActiveGlow();
                    return;
                }

                int slot = ComputeInsertSlot(panelPos);
                _currentDropSlot = slot;

                // 若放開後仍在原位置（slot == oldIdx 或 oldIdx + 1），不顯示任何光條
                if (slot == _dragSourceIndex || slot == _dragSourceIndex + 1)
                {
                    ClearActiveGlow();
                }
                else if (slot >= 0 && slot < _dropBars.Count)
                {
                    SetActiveGlow(_dropBars[slot]);
                }
            };

            card.PreviewMouseLeftButtonUp += (_, e) =>
            {
                if (_isDraggingSourceCard)
                {
                    EndDrag(commitDrop: true);
                    e.Handled = true;
                }
                else
                {
                    _dragSourceName = null;
                    _dragSourceIndex = -1;
                }
            };

            card.LostMouseCapture += (_, _) =>
            {
                if (_isDraggingSourceCard)
                    EndDrag(commitDrop: false);
            };

            return card;
        }

        private Grid BuildCardContent(string displayName, int rank, string tagText, bool isDisabled, string sourceName, bool includeInteractiveButton)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // grip
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // index
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // name
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // badge
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // toggle icon

            var grip = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M9,5A1.5,1.5 0 1,1 7.5,3.5A1.5,1.5 0 0,1 9,5M15,5A1.5,1.5 0 1,1 13.5,3.5A1.5,1.5 0 0,1 15,5M9,12A1.5,1.5 0 1,1 7.5,10.5A1.5,1.5 0 0,1 9,12M15,12A1.5,1.5 0 1,1 13.5,10.5A1.5,1.5 0 0,1 15,12M9,19A1.5,1.5 0 1,1 7.5,17.5A1.5,1.5 0 0,1 9,19M15,19A1.5,1.5 0 1,1 13.5,17.5A1.5,1.5 0 0,1 15,19Z"),
                Fill = new SolidColorBrush(Color.FromRgb(0x6E, 0x76, 0x84)),
                Width = 11,
                Height = 14,
                Stretch = Stretch.Uniform,
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(grip, 0);
            grid.Children.Add(grip);

            var rankTxt = new TextBlock
            {
                Text = rank.ToString(),
                Foreground = new SolidColorBrush(Color.FromRgb(0x8E, 0x96, 0xA4)),
                FontSize = 11.5,
                FontWeight = FontWeights.Bold,
                Width = 16,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(rankTxt, 1);
            grid.Children.Add(rankTxt);

            var nameTxt = new TextBlock
            {
                Text = displayName,
                Foreground = new SolidColorBrush(Color.FromRgb(0xF2, 0xF4, 0xF8)),
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                TextDecorations = isDisabled ? TextDecorations.Strikethrough : null,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(nameTxt, 2);
            grid.Children.Add(nameTxt);

            var badge = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0x1E, 0xEA, 0xEC, 0xEF)),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(6, 2, 6, 2),
                Margin = new Thickness(6, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = tagText,
                    Foreground = new SolidColorBrush(Color.FromRgb(0xB8, 0xBE, 0xC9)),
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold
                }
            };
            Grid.SetColumn(badge, 3);
            grid.Children.Add(badge);

            const string eyeOpenPath = "M12,4.5C7,4.5 2.73,7.61 1,12C2.73,16.39 7,19.5 12,19.5C17,19.5 21.27,16.39 23,12C21.27,7.61 17,4.5 12,4.5M12,17A5,5 0 0,1 7,12A5,5 0 0,1 12,7A5,5 0 0,1 17,12A5,5 0 0,1 12,17M12,9A3,3 0 0,0 9,12A3,3 0 0,0 12,15A3,3 0 0,0 15,12A3,3 0 0,0 12,9Z";
            const string eyeOffPath = "M11.83,9L15,12.16C15,12.11 15,12.05 15,12A3,3 0 0,0 12,9C11.94,9 11.89,9 11.83,9M7.53,9.8L9.08,11.35C9.03,11.56 9,11.77 9,12A3,3 0 0,0 12,15C12.22,15 12.44,14.97 12.65,14.92L14.2,16.47C13.53,16.8 12.79,17 12,17A5,5 0 0,1 7,12C7,11.21 7.2,10.47 7.53,9.8M2,4.27L4.28,6.55L4.73,7C3.08,8.3 1.78,10 1,12C2.73,16.39 7,19.5 12,19.5C13.55,19.5 15.03,19.2 16.38,18.66L16.81,19.08L19.73,22L21,20.73L3.27,3M12,7A5,5 0 0,1 17,12C17,12.64 16.87,13.26 16.64,13.82L19.57,16.75C21.07,15.5 22.27,13.86 23,12C21.27,7.61 17,4.5 12,4.5C10.6,4.5 9.26,4.75 8,5.2L10.17,7.35C10.74,7.13 11.35,7 12,7Z";

            var iconPath = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(isDisabled ? eyeOffPath : eyeOpenPath),
                Fill = new SolidColorBrush(isDisabled ? Color.FromRgb(0xFF, 0x5F, 0x56) : Color.FromRgb(0xEA, 0xEC, 0xEF)),
                Width = 14,
                Height = 14,
                Stretch = Stretch.Uniform
            };

            if (includeInteractiveButton)
            {
                var toggleBtn = new System.Windows.Controls.Button
                {
                    Width = 26,
                    Height = 26,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    Background = System.Windows.Media.Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    ToolTip = isDisabled
                        ? (IsEn ? "Click to enable source" : "點擊啟用此來源")
                        : (IsEn ? "Click to disable source" : "點擊禁用此來源"),
                    Content = iconPath
                };
                var toggleTemplate = new ControlTemplate(typeof(System.Windows.Controls.Button));
                var bdFactory = new FrameworkElementFactory(typeof(Border));
                bdFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
                bdFactory.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
                var cpFactory = new FrameworkElementFactory(typeof(ContentPresenter));
                cpFactory.SetValue(HorizontalAlignmentProperty, System.Windows.HorizontalAlignment.Center);
                cpFactory.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
                bdFactory.AppendChild(cpFactory);
                toggleTemplate.VisualTree = bdFactory;
                toggleBtn.Template = toggleTemplate;

                toggleBtn.Click += (_, ev) =>
                {
                    ev.Handled = true;
                    ToggleSourceDisabled(sourceName);
                };
                Grid.SetColumn(toggleBtn, 4);
                grid.Children.Add(toggleBtn);
            }
            else
            {
                var iconWrap = new Border
                {
                    Width = 26,
                    Height = 26,
                    Child = iconPath
                };
                Grid.SetColumn(iconWrap, 4);
                grid.Children.Add(iconWrap);
            }

            return grid;
        }

        private static Border CreateDropEdgeBar()
        {
            return new Border
            {
                Height = 3,
                CornerRadius = new CornerRadius(2),
                Margin = new Thickness(6, 3, 6, 3),
                Background = new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF)),
                Opacity = 0.0,
                Effect = new DropShadowEffect
                {
                    Color = Colors.White,
                    BlurRadius = 10,
                    ShadowDepth = 0,
                    Opacity = 0.9
                }
            };
        }

        private void SetActiveGlow(Border bar)
        {
            if (_activeGlowBar == bar) return;
            ClearActiveGlow();
            _activeGlowBar = bar;
            bar.BeginAnimation(OpacityProperty, null);
            bar.Opacity = 1.0;
        }

        private void ClearActiveGlow()
        {
            if (_activeGlowBar != null)
            {
                _activeGlowBar.BeginAnimation(OpacityProperty, null);
                _activeGlowBar.Opacity = 0.0;
                _activeGlowBar = null;
            }
        }

        private void ToggleSourceDisabled(string sourceName)
        {
            _settings.DisabledSources ??= new List<string>();
            int idx = _settings.DisabledSources.FindIndex(s => string.Equals(s, sourceName, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
                _settings.DisabledSources.RemoveAt(idx);
            else
                _settings.DisabledSources.Add(sourceName);

            _settings.Save();
            _onSettingsApplied?.Invoke();
            RebuildSourceOrderCards(animateMovedSource: null);
        }

        private string GetSourceDisplayName(string source) => source switch
        {
            "QQ Music" => IsEn ? "QQ Music" : "QQ 音樂",
            "NetEase" => IsEn ? "NetEase Music" : "網易雲音樂",
            "Kugou" => IsEn ? "Kugou Music" : "酷狗音樂",
            "Qishui" => IsEn ? "Qishui Music" : "汽水音樂",
            "LRCLIB" => "LRCLIB",
            "Musixmatch" => "Musixmatch",
            _ => source
        };

        private string GetSourceBadge(string source) => source switch
        {
            "QQ Music" or "NetEase" or "Kugou" or "Qishui" or "Musixmatch" => IsEn ? "Word" : "逐字",
            "LRCLIB" => IsEn ? "Word/Line" : "逐字/行",
            _ => IsEn ? "Line" : "行同步"
        };

        private static T? FindAncestor<T>(DependencyObject? obj) where T : DependencyObject
        {
            while (obj != null)
            {
                if (obj is T match) return match;
                obj = VisualTreeHelper.GetParent(obj);
            }
            return null;
        }

        private void BtnRepairDeps_Click(object sender, RoutedEventArgs e)
        {
            var installer = _qishuiInstaller ?? new QishuiServiceInstaller();
            var dlg = new DependencyDialog(_settings, installer, onRepaired: () => _onSettingsApplied?.Invoke())
            {
                Owner = this
            };
            dlg.ShowDialog();
        }

        private void ProviderText_LostFocus(object sender, RoutedEventArgs e)
        {
            if (_isInitializing) return;
            _settings.NeteaseCookie = (TxtNeteaseCookie.Text ?? "").Trim();
            _settings.QqCookie = (TxtQqCookie.Text ?? "").Trim();
            string url = (TxtQishuiUrl.Text ?? "").Trim();
            _settings.QishuiServiceUrl = string.IsNullOrEmpty(url) ? "http://127.0.0.1:3300" : url;
            _settings.QishuiServicePath = (TxtQishuiPath.Text ?? "").Trim();
            _settings.Save();
            _onSettingsApplied?.Invoke();
        }

        private void BtnBrowseQishui_Click(object sender, RoutedEventArgs e)
        {
            using var dlg = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = IsEn ? "Select qishui-api folder (containing src/index.js)" : "選擇 qishui-api 資料夾（含 src/index.js）",
                UseDescriptionForTitle = true
            };
            if (!string.IsNullOrWhiteSpace(_settings.QishuiServicePath) && Directory.Exists(_settings.QishuiServicePath))
                dlg.InitialDirectory = _settings.QishuiServicePath;

            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                TxtQishuiPath.Text = dlg.SelectedPath;
                _settings.QishuiServicePath = dlg.SelectedPath;
                _settings.Save();
                _onSettingsApplied?.Invoke();
            }
        }

        private void TxtMxmToken_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            if (_suppressTokenTextChanged || _isInitializing) return;
            _isShowingAnonInBox = false;
        }

        private void TxtMxmToken_LostFocus(object sender, RoutedEventArgs e)
        {
            if (_isShowingAnonInBox) return;

            string v = TxtMxmToken.Text.Trim();
            if (v == _settings.MxmUserToken) return;

            _settings.MxmUserToken = v;
            _settings.Save();
            UpdateMxmTokenStatus();
            _onSettingsApplied?.Invoke();
        }

        private async void BtnMxmFetchAnon_Click(object sender, RoutedEventArgs e)
        {
            BtnMxmFetchAnon.IsEnabled = false;
            LblMxmTokenStatus.Text = IsEn ? "Requesting…" : "申請中…";

            try
            {
                var svc = new MusixmatchService(_settings);
                string? tok = await svc.RequestAnonymousTokenValueAsync();
                if (!string.IsNullOrEmpty(tok))
                {
                    _settings.MxmUserToken = "";
                    _settings.Save();
                    SetTokenBoxDisplay(tok, isAnon: true);
                    LblMxmTokenStatus.Text = IsEn
                        ? "Anonymous token acquired."
                        : "已取得並套用匿名權杖。";
                    _onSettingsApplied?.Invoke();
                }
                else
                {
                    LblMxmTokenStatus.Text = IsEn
                        ? "Failed — possibly rate limited, retry in a minute."
                        : "取得失敗 — 可能被限流或網路異常，請一分鐘後再試。";
                }
            }
            finally
            {
                BtnMxmFetchAnon.IsEnabled = true;
            }
        }

        private void BtnMxmClearToken_Click(object sender, RoutedEventArgs e)
        {
            _settings.MxmUserToken = "";
            _settings.Save();
            new MusixmatchTokenStore().Clear();
            SetTokenBoxDisplay("", isAnon: false);
            UpdateMxmTokenStatus();
            _onSettingsApplied?.Invoke();
        }

        private void SetTokenBoxDisplay(string text, bool isAnon)
        {
            if (TxtMxmToken == null) return;
            _suppressTokenTextChanged = true;
            TxtMxmToken.Text = text;
            _isShowingAnonInBox = isAnon;
            _suppressTokenTextChanged = false;
        }

        public void UpdateMxmTokenStatus()
        {
            if (LblMxmTokenStatus == null) return;

            var svc = new MusixmatchService(_settings);
            bool hasUser = !string.IsNullOrWhiteSpace(_settings.MxmUserToken);
            string? anonToken = svc.PeekCachedToken();
            bool hasAnon = !string.IsNullOrEmpty(anonToken);

            if (hasUser)
            {
                SetTokenBoxDisplay(_settings.MxmUserToken, isAnon: false);
            }
            else if (hasAnon)
            {
                SetTokenBoxDisplay(anonToken!, isAnon: true);
            }
            else if (_isShowingAnonInBox)
            {
                SetTokenBoxDisplay("", isAnon: false);
            }

            LblMxmTokenStatus.Text = hasUser
                ? (IsEn ? "Using your token." : "使用你提供的權杖。")
                : hasAnon
                    ? (IsEn ? "Using an auto-acquired anonymous token." : "使用自動取得的匿名權杖。")
                    : _settings.MxmAutoMint
                        ? (IsEn ? "No token yet — will be requested on first use." : "尚無權杖 — 首次使用時自動申請。")
                        : (IsEn ? "No token; auto-acquire is off." : "無權杖，且已關閉自動申請。");
        }

        private void Slider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_isInitializing) return;
            UpdateLabels();

            _settings.MultiLineCount = (int)Math.Round(SldMultiLines.Value);
            _settings.PrimaryFontSize = Math.Round(SldFontSize.Value, 1);
            _settings.SecondaryFontSize = Math.Round(SldSecFontSize.Value, 1);
            _settings.AcrylicTransparency = Math.Round(SldTransparency.Value, 2);
            _settings.EdgeBlurRadius = Math.Round(SldBlur.Value, 0);
            _settings.LiquidGlassHighlight = Math.Round(SldGlassHighlight.Value, 2);
            _settings.LiquidGlassThickness = Math.Round(SldGlassThickness.Value, 2);
            _settings.LiquidGlassDistortion = Math.Round(SldGlassDistortion.Value, 2);
            _settings.LiquidGlassDispersion = Math.Round(SldGlassDispersion.Value, 2);
            _settings.HighPerfRealtimeMorphRefraction = ChkHighPerfMorphRefraction.IsChecked == true;
            _settings.FollowDisplayRefreshRate = ChkFollowRefreshRate.IsChecked == true;
            _settings.TargetRefreshRateHz = Math.Clamp((int)Math.Round(SldRefreshRateHz.Value), 30, 240);
            if (ManualRefreshRatePanel != null)
                ManualRefreshRatePanel.Visibility = _settings.FollowDisplayRefreshRate ? Visibility.Collapsed : Visibility.Visible;
            _settings.IslandWidth = Math.Round(SldWidth.Value, 0);
            _settings.MaxAdaptiveWidth = Math.Round(SldMultiMaxWidth.Value, 0);
            _settings.LyricOffsetMs = (int)Math.Round(SldOffset.Value);
            _settings.WordSyncOffsetMs = (int)Math.Round(SldWordOffset.Value);
            _settings.PlainLyricScrollSeconds = Math.Round(SldPlainScrollSec.Value, 0);

            ApplyWindowMaterial();
            _settings.Save();
            _onSettingsApplied?.Invoke();
        }

        private void BtnReset_Click(object sender, RoutedEventArgs e)
        {
            var def = new AppSettings();
            _settings.IsIslandMode = def.IsIslandMode;
            _settings.DisplayMode = def.DisplayMode;
            _settings.MultiLineCount = def.MultiLineCount;
            _settings.AutoAdaptiveWidth = def.AutoAdaptiveWidth;
            _settings.MaxAdaptiveWidth = def.MaxAdaptiveWidth;
            _settings.IsLocked = def.IsLocked;
            _settings.MaterialStyle = def.MaterialStyle;
            _settings.AcrylicTransparency = def.AcrylicTransparency;
            _settings.EdgeBlurRadius = def.EdgeBlurRadius;
            _settings.LiquidGlassHighlight = def.LiquidGlassHighlight;
            _settings.LiquidGlassThickness = def.LiquidGlassThickness;
            _settings.LiquidGlassDistortion = def.LiquidGlassDistortion;
            _settings.LiquidGlassDispersion = def.LiquidGlassDispersion;
            _settings.HighPerfRealtimeMorphRefraction = def.HighPerfRealtimeMorphRefraction;
            _settings.FollowDisplayRefreshRate = def.FollowDisplayRefreshRate;
            _settings.TargetRefreshRateHz = def.TargetRefreshRateHz;
            _settings.GpuPreference = def.GpuPreference;
            GpuPreferenceHelper.Apply(_settings.GpuPreference);
            _settings.PrimaryFontSize = def.PrimaryFontSize;
            _settings.SecondaryFontSize = def.SecondaryFontSize;
            _settings.IslandWidth = def.IslandWidth;
            _settings.LyricOffsetMs = def.LyricOffsetMs;
            _settings.PlainLyricScrollSeconds = def.PlainLyricScrollSeconds;
            _settings.EnableLineSlideAnim = def.EnableLineSlideAnim;
            _settings.EnableMarqueeScroll = def.EnableMarqueeScroll;
            _settings.AnimationStyle = def.AnimationStyle;
            _settings.Language = def.Language;
            _settings.ProviderPreference = def.ProviderPreference;
            _settings.EnableWordSync = def.EnableWordSync;
            _settings.WordSyncOffsetMs = def.WordSyncOffsetMs;
            _settings.NeteaseCookie = def.NeteaseCookie;
            _settings.QqCookie = def.QqCookie;
            _settings.QishuiServiceUrl = def.QishuiServiceUrl;
            _settings.QishuiServicePath = def.QishuiServicePath;
            _settings.QishuiAutoStart = def.QishuiAutoStart;
            _settings.AutoInstallQishui = def.AutoInstallQishui;
            _settings.PinnedSource = def.PinnedSource;
            _settings.SourceOrder = AppSettings.DefaultSourceOrder();
            _settings.DisabledSources = new List<string>();
            _settings.EnableStartupSelfCheck = def.EnableStartupSelfCheck;
            _settings.ScriptMode = def.ScriptMode;
            _settings.SourceOffsets.Clear();
            _settings.MxmAutoMint = def.MxmAutoMint;
            _settings.MxmUserToken = def.MxmUserToken;
            new MusixmatchTokenStore().Clear();
            _settings.Save();

            _isInitializing = true;
            LoadValuesToUi();
            _isInitializing = false;
            _onSettingsApplied?.Invoke();
        }

        private void BtnOpenConfig_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                _settings.Save();
                if (File.Exists(AppSettings.ConfigPath))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = AppSettings.ConfigPath,
                        UseShellExecute = true
                    });
                }
            }
            catch { }
        }

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
                DragMove();
        }

        private void BtnMacClose_Click(object sender, RoutedEventArgs e)
        {
            var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(150));
            fade.Completed += (_, _) => Close();
            BeginAnimation(OpacityProperty, fade);
        }

        private void BtnMacMinimize_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }

        private void BtnMacZoom_Click(object sender, RoutedEventArgs e)
        {
            _isExpanded = !_isExpanded;
            Height = _isExpanded ? 784 : 684;
            Width = _isExpanded ? 534 : 474;
        }
    }
}
