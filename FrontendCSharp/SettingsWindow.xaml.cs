using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Point = System.Windows.Point;
using Color = System.Windows.Media.Color;

namespace SpotifyLyricsIsland
{
    public partial class SettingsWindow : Window
    {
        private readonly AppSettings _settings;
        private readonly Action _onSettingsApplied;
        private bool _isInitializing = true;
        private bool _isExpanded = false;
        private bool _isShowingAnonInBox = false;
        private bool _suppressTokenTextChanged = false;

        private bool IsEn => _settings.Language == "en";

        public SettingsWindow(AppSettings settings, Action onSettingsApplied)
        {
            InitializeComponent();
            _settings = settings;
            _onSettingsApplied = onSettingsApplied;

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

            SldMultiLines.Value = _settings.MultiLineCount;
            SldFontSize.Value = _settings.PrimaryFontSize;
            SldSecFontSize.Value = _settings.SecondaryFontSize;
            SldTransparency.Value = _settings.AcrylicTransparency;
            SldBlur.Value = _settings.EdgeBlurRadius;
            SldGlassHighlight.Value = _settings.LiquidGlassHighlight;
            SldWidth.Value = _settings.IslandWidth;
            SldMultiMaxWidth.Value = _settings.MaxAdaptiveWidth;
            SldOffset.Value = _settings.LyricOffsetMs;
            SldPlainScrollSec.Value = _settings.PlainLyricScrollSeconds;

            RbAnimKaraoke.IsChecked = _settings.AnimationStyle == LyricAnimationStyle.KaraokeGradient;
            RbAnimGlow.IsChecked = _settings.AnimationStyle == LyricAnimationStyle.GlowPulse;
            RbAnimClassic.IsChecked = _settings.AnimationStyle == LyricAnimationStyle.ClassicClean;

            RbLangZh.IsChecked = _settings.Language != "en";
            RbLangEn.IsChecked = _settings.Language == "en";

            RbProvLrclibFirst.IsChecked = _settings.ProviderPreference == LyricsProviderPreference.LrclibFirst;
            RbProvMxmFirst.IsChecked = _settings.ProviderPreference == LyricsProviderPreference.MusixmatchFirst;
            RbProvLrclibOnly.IsChecked = _settings.ProviderPreference == LyricsProviderPreference.LrclibOnly;
            RbProvMxmOnly.IsChecked = _settings.ProviderPreference == LyricsProviderPreference.MusixmatchOnly;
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
                byte baseTop = (byte)Math.Clamp((int)Math.Round((1.0 - trans) * 185 + 32), 48, 225);
                byte baseBot = (byte)Math.Clamp((int)Math.Round((1.0 - trans) * 210 + 28), 40, 238);

                var bg = new LinearGradientBrush
                {
                    StartPoint = new Point(0.0, 0.0),
                    EndPoint = new Point(1.0, 1.0)
                };
                bg.GradientStops.Add(new GradientStop(Color.FromArgb(baseTop, 0x1D, 0x20, 0x29), 0.0));
                bg.GradientStops.Add(new GradientStop(Color.FromArgb(baseBot, 0x11, 0x12, 0x17), 1.0));
                MainCard.Background = bg;

                byte rimTop = (byte)Math.Clamp((int)Math.Round(65 + hi * 95), 40, 175);
                byte rimBot = (byte)Math.Clamp((int)Math.Round(30 + hi * 55), 20, 110);
                var border = new LinearGradientBrush
                {
                    StartPoint = new Point(0.0, 0.0),
                    EndPoint = new Point(1.0, 1.0)
                };
                border.GradientStops.Add(new GradientStop(Color.FromArgb(rimTop, 255, 255, 255), 0.0));
                border.GradientStops.Add(new GradientStop(Color.FromArgb(24, 255, 255, 255), 0.5));
                border.GradientStops.Add(new GradientStop(Color.FromArgb(rimBot, 210, 228, 255), 1.0));
                MainCard.BorderBrush = border;

                SettingsGlassSpecular.Visibility = Visibility.Visible;
                SettingsGlassSpecular.Opacity = 0.28 + hi * 0.72;
            }
            else
            {
                byte alpha = (byte)Math.Clamp((int)Math.Round((1.0 - trans * 0.55) * 245), 120, 248);
                MainCard.Background = new SolidColorBrush(Color.FromArgb(alpha, 0x12, 0x12, 0x16));
                MainCard.BorderBrush = new SolidColorBrush(Color.FromArgb(0x28, 255, 255, 255));
                SettingsGlassSpecular.Visibility = Visibility.Collapsed;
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
                LblOffsetTitle.Text = "Lyric Timing Offset";
                LblPlainScrollTitle.Text = "Unsynced Lyrics Scroll Duration (0 = Auto)";

                LblLanguageTitle.Text = "Language / 語言";
                LblLanguageSub.Text = "Switch Settings UI and tray menu language";
                BtnReset.Content = "Reset Defaults";
                BtnOpenConfig.Content = "Open config.json";

                SecSourceHeader.Text = "Lyrics Source";
                LblProviderTitle.Text = "Provider Priority";
                RbProvLrclibFirst.Content = "LRCLIB → Musixmatch";
                RbProvMxmFirst.Content = "Musixmatch → LRCLIB";
                RbProvLrclibOnly.Content = "LRCLIB only";
                RbProvMxmOnly.Content = "Musixmatch only";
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
                LblOffsetTitle.Text = "歌詞時間軸偏移微調";
                LblPlainScrollTitle.Text = "純歌詞滾動時間（0 = 自動依歌長）";

                LblLanguageTitle.Text = "語言 / Language";
                LblLanguageSub.Text = "切換介面與系統匣顯示語言";
                BtnReset.Content = "重置預設值";
                BtnOpenConfig.Content = "開啟 config.json";

                SecSourceHeader.Text = "歌詞來源";
                LblProviderTitle.Text = "來源優先順序";
                RbProvLrclibFirst.Content = "LRCLIB → Musixmatch";
                RbProvMxmFirst.Content = "Musixmatch → LRCLIB";
                RbProvLrclibOnly.Content = "僅 LRCLIB";
                RbProvMxmOnly.Content = "僅 Musixmatch";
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
            LblWidthVal.Text = $"{(int)Math.Round(SldWidth.Value)} px";
            LblMultiMaxWidthVal.Text = $"{(int)Math.Round(SldMultiMaxWidth.Value)} px";
            int off = (int)Math.Round(SldOffset.Value);
            LblOffsetVal.Text = off >= 0 ? $"+{off} ms" : $"{off} ms";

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

        private void Language_Changed(object sender, RoutedEventArgs e)
        {
            if (_isInitializing) return;
            _settings.Language = RbLangEn.IsChecked == true ? "en" : "zh";
            ApplyLanguageTexts();
            UpdateLabels();
            _settings.Save();
            _onSettingsApplied?.Invoke();
        }

        private void Provider_Changed(object sender, RoutedEventArgs e)
        {
            if (_isInitializing) return;

            if (RbProvLrclibFirst.IsChecked == true) _settings.ProviderPreference = LyricsProviderPreference.LrclibFirst;
            else if (RbProvMxmFirst.IsChecked == true) _settings.ProviderPreference = LyricsProviderPreference.MusixmatchFirst;
            else if (RbProvLrclibOnly.IsChecked == true) _settings.ProviderPreference = LyricsProviderPreference.LrclibOnly;
            else _settings.ProviderPreference = LyricsProviderPreference.MusixmatchOnly;

            _settings.Save();
            _onSettingsApplied?.Invoke();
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
            _settings.IslandWidth = Math.Round(SldWidth.Value, 0);
            _settings.MaxAdaptiveWidth = Math.Round(SldMultiMaxWidth.Value, 0);
            _settings.LyricOffsetMs = (int)Math.Round(SldOffset.Value);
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
