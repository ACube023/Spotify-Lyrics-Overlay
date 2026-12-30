using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace SpotifyLyricsIsland
{
    public partial class MainWindow : Window
    {
        private Process? _cppBackendProcess;
        private readonly LyricsService _lyrics;
        private readonly AudioVolumeMonitor _audioMonitor = new();
        private readonly LiquidGlassRefraction _glassRefraction = new();
        private DispatcherTimer? _glassRefractionTimer;
        private NotifyIcon? _trayIcon;
        private AppSettings _settings;
        private SettingsWindow? _settingsWindow;

        // =========================================================================
        // 管線 1：歌詞時間軸、漸層進度與無裁切跑馬燈運算 (獨立 60Hz 節流管線)
        // =========================================================================
        private readonly DispatcherTimer _lyricsRenderTimer;
        private string _currentTrackKey = "";
        private string _trackTitle = "";
        private string _trackArtist = "";
        private bool _isPlaying = false;
        private long _basePositionMs = 0;
        private long _durationMs = 0;
        private long _lastSyncTick = Environment.TickCount64;

        private LyricsResult _rawLyrics = new();
        private LyricsResult _currentLyrics = new();
        private int _activeLineIndex = -1;
        private LyricScriptMode _lastAppliedScriptMode = LyricScriptMode.Original;

        private double _primaryTextMeasuredWidth = 0;
        private double _secondaryTextMeasuredWidth = 0;
        private double _primaryScrollOffset = 0;
        private double _secondaryScrollOffset = 0;
        private long _lineChangedTick = Environment.TickCount64;
        private long _lastLyricFrameTick = Environment.TickCount64;
        private double _lastAppliedWhiteStop = -1;
        private double _displayedGradientProgress = 0.0;
        private int _lastGradientLineIndex = -1;
        private bool _isProbing = false;
        private const int HOTKEY_OFFSET_LEFT_ID = 9002;
        private const int HOTKEY_OFFSET_RIGHT_ID = 9003;
        private const uint VK_LEFT = 0x25;
        private const uint VK_RIGHT = 0x27;
        private double[]? _wordXCache;
        private readonly Dictionary<int, double[]> _multiWordCache = new();

        // 多行圓角長方形模式狀態
        private readonly List<TextBlock> _multiLineBlocks = new();
        private GradientStop? _multiActiveWhiteEnd;
        private GradientStop? _multiActiveGrayStart;
        private Grid? _multiActiveMarqueeHost;
        private TranslateTransform? _multiActiveMarqueeTransform;
        private double _multiActiveMeasuredWidth = 0;
        private double _multiActiveScrollOffset = 0;

        // 非實時純文字歌詞平滑滾動狀態
        private double _plainTotalHeight = 0;
        private double _plainMaxLineWidth = 220;
        private string _lastTrayLanguage = "";

        private bool IsPlainScrollMode => _currentLyrics.Lines.Count > 0 && !_currentLyrics.IsSynced;
        private bool IsEn => _settings.Language == "en";

        // =========================================================================
        // 管線 2：動態島幾何形變、自適應寬度與音量律動運算 (完全獨立於歌詞管線)
        // =========================================================================
        private readonly DispatcherTimer _islandPhysicsTimer;
        private bool _isIslandMorphing = false;
        private double _refractionOpacityCur = 1.0;
        private double _morphStartW;
        private double _morphStartH;
        private double _morphStartR;
        private long _morphStartTick;
        private const double MorphDurationMs = 240.0;
        private double _curWidth;
        private double _curHeight;
        private double _curRadius;
        private double _targetWidth;
        private double _targetHeight;
        private double _targetRadius;
        private double _anchorCenterX;
        private bool _isDraggingWindow = false;
        private int _lastMaskPxW = -1;
        private int _lastMaskPxH = -1;
        private int _lastMaskPxR = -1;
        private readonly RectangleGeometry _clipGeometry = new();

        // 左側音量動畫平滑狀態
        private double _smoothBar1 = 0.20;
        private double _smoothBar2 = 0.25;
        private double _smoothBar3 = 0.18;
        private double _volumePhase = 0.0;

        public MainWindow()
        {
            InitializeComponent();
            _settings = AppSettings.Load();
            _lyrics = new LyricsService(_settings);

            _curWidth = _targetWidth = _settings.IslandWidth;
            _curHeight = _targetHeight = 82;
            _curRadius = _targetRadius = 41;

            Width = _curWidth;
            Height = _curHeight;
            RootGrid.Clip = _clipGeometry;

            RestoreWindowPosition();
            GpuPreferenceHelper.Apply(_settings.GpuPreference);
            SetupTrayIcon();

            // 管線 1：歌詞動畫與時間軸同步 (60Hz，不碰視窗幾何與 DWM)
            _lyricsRenderTimer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(16)
            };
            _lyricsRenderTimer.Tick += LyricsRenderTimer_Tick;

            // 管線 2：動態島形變與媒體音量律動 (60Hz，不碰歌詞文字與漸層)
            _islandPhysicsTimer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(16)
            };
            _islandPhysicsTimer.Tick += IslandPhysicsTimer_Tick;

            // 管線 3：Liquid Glass 即時水滴折射扭曲 (60Hz Render 優先度，靜止時雜湊快取跳過重算，幾乎零負載)
            _glassRefractionTimer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(16)
            };
            _glassRefractionTimer.Tick += GlassRefractionTimer_Tick;

            LocationChanged += (_, _) =>
            {
                if (_settings.IsIslandMode && _settings.MaterialStyle == BackdropMaterialStyle.LiquidGlass)
                    UpdateLiquidGlassRefractionFrame();
            };

            Loaded += MainWindow_Loaded;
            Closed += MainWindow_Closed;
        }

        private void RestoreWindowPosition()
        {
            var workArea = SystemParameters.WorkArea;
            if (_settings.WindowCenterX >= workArea.Left + 80 && _settings.WindowCenterX <= workArea.Right - 80)
            {
                _anchorCenterX = _settings.WindowCenterX;
                Left = _anchorCenterX - Width / 2.0;
                Top = Math.Clamp(_settings.WindowTop, workArea.Top, Math.Max(workArea.Top + 40, workArea.Bottom - 100));
            }
            else
            {
                // 首次開啟（設定檔為空或無效座標）自動偵測螢幕解析度並置於頂部中央
                PositionAtTopCenter();
            }
        }

        private void PositionAtTopCenter()
        {
            var workArea = SystemParameters.WorkArea;
            _anchorCenterX = workArea.Left + workArea.Width / 2.0;
            Left = _anchorCenterX - Width / 2.0;
            Top = workArea.Top + 14;
            _settings.WindowCenterX = _anchorCenterX;
            _settings.WindowTop = Top;
            _settings.Save();
        }

        private void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            ApplySettingsToUi(animate: false);

            var helper = new WindowInteropHelper(this);
            Win32AcrylicHelper.RegisterHotKey(helper.Handle, Win32AcrylicHelper.HOTKEY_ID,
                Win32AcrylicHelper.MOD_CONTROL | Win32AcrylicHelper.MOD_ALT, Win32AcrylicHelper.VK_L);
            Win32AcrylicHelper.RegisterHotKey(helper.Handle, HOTKEY_OFFSET_LEFT_ID,
                Win32AcrylicHelper.MOD_CONTROL | Win32AcrylicHelper.MOD_ALT, VK_LEFT);
            Win32AcrylicHelper.RegisterHotKey(helper.Handle, HOTKEY_OFFSET_RIGHT_ID,
                Win32AcrylicHelper.MOD_CONTROL | Win32AcrylicHelper.MOD_ALT, VK_RIGHT);

            HwndSource.FromHwnd(helper.Handle)?.AddHook(WndProc);

            if (_settings.IsLocked)
            {
                Win32AcrylicHelper.SetClickThrough(this, true);
            }

            _lastLyricFrameTick = Environment.TickCount64;
            _lyricsRenderTimer.Start();
            _islandPhysicsTimer.Start();

            StartBackgroundProbe();
            StartCppBackend();
        }

        private void StartBackgroundProbe()
        {
            if (_isProbing) return;
            _isProbing = true;
            var progress = new Progress<string>(msg =>
            {
                if (string.IsNullOrEmpty(_currentTrackKey) && !string.IsNullOrWhiteSpace(msg))
                {
                    TransitionToLyricLine(msg, IsEn ? "Auto-detecting best lyric source" : "自動探測最佳歌詞來源與憑證");
                    RebuildMultiLineVisuals();
                    RecalculateTargetDimensions(immediate: false);
                }
            });

            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                try
                {
                    await _lyrics.InitializeAsync(progress);

                    bool shouldCheckDeps = !_settings.FirstRunCheckDone || _settings.EnableStartupSelfCheck;
                    if (shouldCheckDeps)
                    {
                        var statuses = await DependencyService.CheckAllAsync(_settings, _lyrics.QishuiInstaller);
                        if (!_settings.FirstRunCheckDone)
                        {
                            _settings.FirstRunCheckDone = true;
                            _settings.Save();
                        }

                        if (DependencyService.HasMissingOrFailed(statuses))
                        {
                            await Dispatcher.InvokeAsync(() =>
                            {
                                var dlg = new DependencyDialog(_settings, _lyrics.QishuiInstaller, statuses, () =>
                                {
                                    if (!string.IsNullOrEmpty(_currentTrackKey))
                                        _currentTrackKey = "";
                                });
                                dlg.Show();
                                dlg.Activate();
                            });
                        }
                    }
                }
                finally
                {
                    await Dispatcher.InvokeAsync(() =>
                    {
                        _isProbing = false;
                        if (string.IsNullOrEmpty(_currentTrackKey))
                        {
                            if (!_lyrics.HasAnyHealthySource)
                            {
                                TransitionToLyricLine(
                                    IsEn ? "Lyric sources unavailable" : "暫時無法連線歌詞來源",
                                    IsEn ? "Click to retry probing" : "點擊此處重新探測");
                            }
                            else
                            {
                                TransitionToLyricLine(
                                    IsEn ? "Waiting for Spotify" : "Spotify 目前未播放",
                                    IsEn ? "Play a song to sync lyrics" : "播放歌曲後靈動島將自動同步歌詞");
                            }
                            RebuildMultiLineVisuals();
                            RecalculateTargetDimensions(immediate: false);
                        }
                    });
                }
            });
        }

        private void NudgeCurrentSourceOffset(int deltaMs)
        {
            string src = _currentLyrics.Source;
            if (string.IsNullOrWhiteSpace(src))
            {
                _settings.LyricOffsetMs = Math.Clamp(_settings.LyricOffsetMs + deltaMs, -1500, 1500);
                _settings.Save();
                _settingsWindow?.SyncExternalState();
                return;
            }

            _settings.SourceOffsets ??= new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            int cur = _settings.SourceOffsets.TryGetValue(src, out var v) ? v : 0;
            int next = Math.Clamp(cur + deltaMs, -1000, 1000);
            _settings.SourceOffsets[src] = next;
            _settings.Save();

            int effective = _lyrics.GetOffsetForSource(src);
            _trayIcon?.ShowBalloonTip(900,
                IsEn ? $"{src} offset adjusted" : $"{src} 時間偏移已調整",
                IsEn ? $"Learned offset: {next:+#;-#;0} ms (total {effective:+#;-#;0} ms)" : $"學習偏移：{next:+#;-#;0} ms（總計 {effective:+#;-#;0} ms）",
                ToolTipIcon.Info);
        }

        // =========================================================================
        // 管線 2 實作：動態島彈簧形變 + 媒體音量即時視覺化
        // =========================================================================
        private void RequestIslandMorph(double newWidth, double newHeight, double newRadius, bool immediate = false)
        {
            // 若目標尺寸幾乎未變動，避免中途打斷正在播放的緩動動畫
            if (!immediate &&
                Math.Abs(newWidth - _targetWidth) < 0.8 &&
                Math.Abs(newHeight - _targetHeight) < 0.8 &&
                Math.Abs(newRadius - _targetRadius) < 0.8)
            {
                return;
            }

            _targetWidth = newWidth;
            _targetHeight = newHeight;
            _targetRadius = newRadius;

            if (immediate)
            {
                _curWidth = _targetWidth;
                _curHeight = _targetHeight;
                _curRadius = _targetRadius;
                _isIslandMorphing = false;
                ApplyIslandGeometry(_curWidth, _curHeight, _curRadius, isFinalFrame: true);
                return;
            }

            // 先快照起點與時間，一次性播放平順的 EaseOutCubic 動畫（不受幀率波動影響）
            _morphStartW = _curWidth;
            _morphStartH = _curHeight;
            _morphStartR = _curRadius;
            _morphStartTick = Environment.TickCount64;
            _isIslandMorphing = true;
        }

        private void IslandPhysicsTimer_Tick(object? sender, EventArgs e)
        {
            // 1. 動態島寬高與圓角：固定起點→終點的 EaseOutCubic 時間曲線，一次到位不卡頓
            if (_isIslandMorphing)
            {
                double elapsed = Math.Max(0.0, Environment.TickCount64 - _morphStartTick);
                double t = Math.Clamp(elapsed / MorphDurationMs, 0.0, 1.0);
                double eased = 1.0 - Math.Pow(1.0 - t, 3.0);

                if (t < 1.0)
                {
                    _curWidth = _morphStartW + (_targetWidth - _morphStartW) * eased;
                    _curHeight = _morphStartH + (_targetHeight - _morphStartH) * eased;
                    _curRadius = _morphStartR + (_targetRadius - _morphStartR) * eased;
                    ApplyIslandGeometry(_curWidth, _curHeight, _curRadius, isFinalFrame: false);
                }
                else
                {
                    _curWidth = _targetWidth;
                    _curHeight = _targetHeight;
                    _curRadius = _targetRadius;
                    _isIslandMorphing = false;
                    ApplyIslandGeometry(_curWidth, _curHeight, _curRadius, isFinalFrame: true);
                    UpdateLiquidGlassRefractionFrame(forceRefresh: true);
                }
            }

            // 2. 左側圖示根據媒體音量與即時音訊峰值變動
            if (_settings.IsIslandMode && LeftIndicator.Visibility == Visibility.Visible)
            {
                UpdateVolumeVisualizer();
            }
        }

        private void UpdateVolumeVisualizer()
        {
            var (peak, volume, isMuted) = _audioMonitor.Sample();

            double target1, target2, target3;
            if (isMuted || volume <= 0.005f || (!_isPlaying && peak < 0.01f))
            {
                target1 = 0.16;
                target2 = 0.22;
                target3 = 0.15;
            }
            else
            {
                _volumePhase += 0.22;
                // 結合「系統/媒體音量比例」與「即時音訊峰值」，確保調大/調小音量或音樂強弱變化都有明顯反應
                double shapedPeak = Math.Pow(peak, 0.65);
                double energy = Math.Clamp(volume * 0.42 + shapedPeak * 0.88, 0.14, 1.0);

                double w1 = 0.78 + 0.22 * Math.Sin(_volumePhase);
                double w2 = 0.88 + 0.16 * Math.Cos(_volumePhase * 1.35);
                double w3 = 0.74 + 0.26 * Math.Sin(_volumePhase * 0.85 + 1.4);

                target1 = Math.Clamp(energy * w1, 0.15, 1.0);
                target2 = Math.Clamp(energy * w2 * 1.08, 0.18, 1.0);
                target3 = Math.Clamp(energy * w3, 0.15, 1.0);
            }

            // 快速上升、平滑回落
            _smoothBar1 += (target1 - _smoothBar1) * (target1 > _smoothBar1 ? 0.48 : 0.22);
            _smoothBar2 += (target2 - _smoothBar2) * (target2 > _smoothBar2 ? 0.52 : 0.24);
            _smoothBar3 += (target3 - _smoothBar3) * (target3 > _smoothBar3 ? 0.45 : 0.20);

            Bar1Scale.ScaleY = _smoothBar1;
            Bar2Scale.ScaleY = _smoothBar2;
            Bar3Scale.ScaleY = _smoothBar3;
        }

        private void ApplyIslandGeometry(double w, double h, double radius, bool isFinalFrame)
        {
            Width = w;
            Height = h;
            if (!_isDraggingWindow)
            {
                Left = _anchorCenterX - w / 2.0;
            }

            if (_settings.IsIslandMode)
            {
                _clipGeometry.Rect = new Rect(0, 0, w, h);
                _clipGeometry.RadiusX = radius;
                _clipGeometry.RadiusY = radius;
                RootGrid.Clip = _clipGeometry;

                IslandBorder.CornerRadius = new CornerRadius(radius);
                InnerEdgeBlurRim.CornerRadius = new CornerRadius(Math.Max(0, radius - 1));
                LiquidGlassSpecularLayer.CornerRadius = new CornerRadius(radius);

                int pxW = (int)Math.Round(w);
                int pxH = (int)Math.Round(h);
                int pxR = (int)Math.Round(radius);

                bool sizeChanged = Math.Abs(pxW - _lastMaskPxW) >= 2 || Math.Abs(pxH - _lastMaskPxH) >= 2 || pxR != _lastMaskPxR;
                if (isFinalFrame || sizeChanged)
                {
                    _lastMaskPxW = pxW;
                    _lastMaskPxH = pxH;
                    _lastMaskPxR = pxR;
                    // 形變過程中僅更新快速 GDI 圓角遮罩，形變結束時才同步 DWM 模糊區域，徹底消除拖影與卡頓
                    Win32AcrylicHelper.ApplyMaskedRoundedBlur(this, w, h, radius, updateDwmBlur: isFinalFrame);
                }
            }
            else
            {
                if (_lastMaskPxW != -1)
                {
                    _lastMaskPxW = -1;
                    RootGrid.Clip = null;
                    Win32AcrylicHelper.DisableBlurAndMask(this);
                }
            }
        }

        // =========================================================================
        // 管線 1 實作：歌詞時間軸、漸層進度與無裁切跑馬燈
        // =========================================================================
        private void LyricsRenderTimer_Tick(object? sender, EventArgs e)
        {
            long nowTick = Environment.TickCount64;
            double dtSeconds = Math.Clamp((nowTick - _lastLyricFrameTick) / 1000.0, 0.004, 0.05);
            _lastLyricFrameTick = nowTick;

            long currentPosMs = _basePositionMs;
            if (_isPlaying)
            {
                currentPosMs += (nowTick - _lastSyncTick);
            }

            bool useWordSync = false;
            int sourceAutoOffset = _lyrics.GetOffsetForSource(_currentLyrics.Source);
            long lookupMs = currentPosMs + _settings.LyricOffsetMs + sourceAutoOffset;
            double targetProgress = 1.0;
            double wordVelocityPerSec = 0.0;

            if (IsPlainScrollMode)
            {
                UpdatePlainLyricsSmoothScroll(currentPosMs);
                return;
            }

            if (_currentLyrics.IsSynced && _currentLyrics.Lines.Count > 0)
            {
                long wordLookupMs = currentPosMs + _settings.WordSyncOffsetMs + sourceAutoOffset;
                long activeLookupMs = _settings.EnableWordSync && _currentLyrics.HasWordTiming
                    ? wordLookupMs
                    : lookupMs;

                int foundIdx = FindActiveLyricIndex(activeLookupMs);
                if (foundIdx >= 0 && foundIdx < _currentLyrics.Lines.Count)
                {
                    var probeLine = _currentLyrics.Lines[foundIdx];
                    if (_settings.EnableWordSync && probeLine.IsWordSynced)
                    {
                        lookupMs = wordLookupMs;
                        useWordSync = true;
                    }
                    else
                    {
                        lookupMs = currentPosMs + _settings.LyricOffsetMs + sourceAutoOffset;
                        foundIdx = FindActiveLyricIndex(lookupMs);
                    }
                }
                else
                {
                    lookupMs = currentPosMs + _settings.LyricOffsetMs + sourceAutoOffset;
                }

                if (foundIdx != _activeLineIndex)
                {
                    _activeLineIndex = foundIdx;
                    if (_activeLineIndex >= 0)
                    {
                        string line1 = _currentLyrics.Lines[_activeLineIndex].Text;
                        string line2 = (_activeLineIndex + 1 < _currentLyrics.Lines.Count)
                            ? _currentLyrics.Lines[_activeLineIndex + 1].Text
                            : $"{_trackTitle} · {_trackArtist}";

                        TransitionToLyricLine(line1, line2);
                        if (_settings.DisplayMode == LyricDisplayMode.MultiLine)
                        {
                            RebuildMultiLineVisuals();
                        }
                        // 每次切換歌詞時，若啟用自適應寬度則依據當前顯示行數的歌詞即時調整視窗寬度
                        if (_settings.AutoAdaptiveWidth || _settings.DisplayMode == LyricDisplayMode.MultiLine)
                        {
                            RecalculateTargetDimensions(immediate: false);
                        }
                    }
                }

                if (_activeLineIndex >= 0 && _activeLineIndex < _currentLyrics.Lines.Count)
                {
                    var activeLine = _currentLyrics.Lines[_activeLineIndex];
                    double[]? xCache = (_settings.DisplayMode == LyricDisplayMode.MultiLine)
                        ? (_multiWordCache.TryGetValue(_activeLineIndex, out var mc) ? mc : null)
                        : _wordXCache;

                    if (useWordSync && activeLine.IsWordSynced && xCache != null)
                    {
                        (targetProgress, wordVelocityPerSec) = ComputeWordProgressAndVelocity(activeLine, xCache, lookupMs);
                    }
                    else
                    {
                        useWordSync = false;
                        long startMs = activeLine.TimeMs;
                        long endMs = (_activeLineIndex + 1 < _currentLyrics.Lines.Count)
                            ? _currentLyrics.Lines[_activeLineIndex + 1].TimeMs
                            : (_durationMs > startMs ? _durationMs : startMs + 4000);

                        long span = Math.Max(300, endMs - startMs);
                        targetProgress = Math.Clamp((double)(lookupMs - startMs) / span, 0.0, 1.0);
                        wordVelocityPerSec = 1000.0 / span;
                    }
                }
            }

            // 平滑漸層運算：每幀以「當前字的瞬時速度 (寬度比例 / 字長秒數)」連續推進，
            // 並以比例修正緩慢對齊目標值，消除逐字跳動與卡頓感；換行或大幅拖曳進度條時直接貼合。
            if (_activeLineIndex != _lastGradientLineIndex)
            {
                _lastGradientLineIndex = _activeLineIndex;
                _displayedGradientProgress = targetProgress;
            }
            else if (!_isPlaying)
            {
                _displayedGradientProgress += (targetProgress - _displayedGradientProgress) * Math.Clamp(dtSeconds * 12.0, 0.0, 0.5);
            }
            else
            {
                double err = targetProgress - _displayedGradientProgress;
                if (err < -0.08 || err > 0.25)
                {
                    _displayedGradientProgress = targetProgress;
                }
                else
                {
                    _displayedGradientProgress += wordVelocityPerSec * dtSeconds;
                    _displayedGradientProgress += (targetProgress - _displayedGradientProgress) * Math.Clamp(dtSeconds * 10.0, 0.0, 0.45);
                }
            }
            _displayedGradientProgress = Math.Clamp(_displayedGradientProgress, 0.0, 1.0);

            UpdateLyricProgressVisual(_displayedGradientProgress, useWordSync);

            if (_settings.DisplayMode != LyricDisplayMode.MultiLine)
            {
                UpdateGpuMarquee(PrimaryMarqueeHost, PrimaryMarqueeTransform, _primaryTextMeasuredWidth, ref _primaryScrollOffset, isPrimary: true, dtSeconds, nowTick);
                if (_settings.DisplayMode == LyricDisplayMode.TwoLine)
                {
                    UpdateGpuMarquee(SecondaryMarqueeHost, SecondaryMarqueeTransform, _secondaryTextMeasuredWidth, ref _secondaryScrollOffset, isPrimary: false, dtSeconds, nowTick);
                }
            }
            else if (_multiActiveMarqueeHost != null && _multiActiveMarqueeTransform != null)
            {
                UpdateGpuMarquee(_multiActiveMarqueeHost, _multiActiveMarqueeTransform, _multiActiveMeasuredWidth, ref _multiActiveScrollOffset, isPrimary: false, dtSeconds, nowTick);
            }
        }

        private int FindActiveLyricIndex(long lookupMs)
        {
            var lines = _currentLyrics.Lines;
            int count = lines.Count;
            if (count == 0 || lookupMs < lines[0].TimeMs) return -1;

            if (_activeLineIndex >= 0 && _activeLineIndex < count && lines[_activeLineIndex].TimeMs <= lookupMs)
            {
                if (_activeLineIndex + 1 >= count || lines[_activeLineIndex + 1].TimeMs > lookupMs)
                    return _activeLineIndex;
                if (_activeLineIndex + 2 >= count || lines[_activeLineIndex + 2].TimeMs > lookupMs)
                    return _activeLineIndex + 1;
            }

            int lo = 0, hi = count - 1, ans = -1;
            while (lo <= hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (lines[mid].TimeMs <= lookupMs)
                {
                    ans = mid;
                    lo = mid + 1;
                }
                else
                {
                    hi = mid - 1;
                }
            }
            return ans;
        }

        private void UpdatePlainLyricsSmoothScroll(long currentPosMs)
        {
            double viewH = PlainLyricsViewport.ActualHeight;
            double viewW = PlainLyricsViewport.ActualWidth;
            if (viewH <= 0 || viewW <= 0) return;

            PlainLyricsStack.Width = viewW;
            double maxScrollY = Math.Max(0.0, _plainTotalHeight - viewH);
            if (maxScrollY <= 0.5)
            {
                PlainScrollTransform.Y = Math.Max(0.0, (viewH - _plainTotalHeight) / 2.0);
                return;
            }

            long trackDur = _durationMs > 1000 ? _durationMs : Math.Max(15000L, _currentLyrics.Lines.Count * 3500L);
            long scrollDurMs;
            if (_settings.PlainLyricScrollSeconds > 0)
            {
                long customMs = (long)Math.Round(_settings.PlainLyricScrollSeconds * 1000.0);
                scrollDurMs = Math.Min(customMs, trackDur);
            }
            else
            {
                scrollDurMs = trackDur;
            }

            scrollDurMs = Math.Max(1000L, scrollDurMs);
            long pos = Math.Max(0L, currentPosMs);

            double t;
            if (scrollDurMs < trackDur)
            {
                long cycle = scrollDurMs * 2L;
                long phase = pos % cycle;
                t = phase <= scrollDurMs
                    ? (double)phase / scrollDurMs
                    : 1.0 - (double)(phase - scrollDurMs) / scrollDurMs;
            }
            else
            {
                t = Math.Clamp((double)pos / scrollDurMs, 0.0, 1.0);
            }

            PlainScrollTransform.Y = -t * maxScrollY;
        }

        private void RebuildPlainLyricsVisuals()
        {
            PlainLyricsStack.Children.Clear();
            _plainTotalHeight = 0;
            _plainMaxLineWidth = 220;

            double rowH = Math.Ceiling(_settings.PrimaryFontSize * 1.55);
            foreach (var line in _currentLyrics.Lines)
            {
                double w = MeasureTextWidth(line.Text, _settings.PrimaryFontSize, FontWeights.Bold);
                if (w > _plainMaxLineWidth) _plainMaxLineWidth = w;

                var tb = new TextBlock
                {
                    Text = line.Text,
                    FontFamily = new System.Windows.Media.FontFamily("Microsoft YaHei UI, Segoe UI"),
                    FontSize = _settings.PrimaryFontSize,
                    FontWeight = FontWeights.Bold,
                    Foreground = System.Windows.Media.Brushes.White,
                    TextAlignment = TextAlignment.Center,
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextWrapping = TextWrapping.NoWrap,
                    Margin = new Thickness(12, 0, 12, 0)
                };
                var rowHost = new Border
                {
                    Height = rowH,
                    Child = tb
                };
                PlainLyricsStack.Children.Add(rowHost);
                _plainTotalHeight += rowH;
            }
        }

        private void UpdateGpuMarquee(
            FrameworkElement host,
            TranslateTransform transform,
            double textWidth,
            ref double offset,
            bool isPrimary,
            double dtSeconds,
            long nowTick)
        {
            double containerWidth = host.ActualWidth;
            if (containerWidth <= 0) return;

            double leftPad = _settings.IsIslandMode ? 36.0 : 8.0;
            double rightPad = _settings.IsIslandMode ? 36.0 : 8.0;
            double usableWidth = Math.Max(40.0, containerWidth - leftPad - rightPad);

            if (!_settings.EnableMarqueeScroll || textWidth <= usableWidth)
            {
                // 上下兩排使用對稱邊距置中，確保精準對齊
                double centeredX = leftPad + Math.Max(0, (usableWidth - textWidth) / 2.0);
                transform.X = centeredX;
                offset = 0;
                return;
            }

            double elapsedSinceChange = (nowTick - _lineChangedTick) / 1000.0;
            if (elapsedSinceChange < 0.85)
            {
                transform.X = leftPad;
                offset = 0;
                return;
            }

            // 完整捲動至文字尾端並保留右側安全餘裕，確保最後一個字完全可見不被裁切
            double maxScroll = Math.Max(0, textWidth - usableWidth + 10.0);
            if (offset < maxScroll)
            {
                offset = Math.Min(maxScroll, offset + 52.0 * dtSeconds);
            }
            transform.X = leftPad - offset;
        }

        private static (double Progress, double VelocityPerSec) ComputeWordProgressAndVelocity(LyricLine line, double[] xCache, long t)
        {
            if (line.Words.Count == 0 || xCache.Length < 2) return (0.0, 0.0);
            double totalPx = Math.Max(1.0, xCache[^1]);
            int wi = -1;
            for (int i = 0; i < line.Words.Count; i++)
            {
                if (line.Words[i].StartMs > t) break;
                wi = i;
            }
            if (wi < 0) return (0.0, 0.0);

            var w = line.Words[wi];
            double wDurMs = Math.Max(20.0, w.EndMs - w.StartMs);
            double x0 = xCache[wi];
            double wpx = Math.Max(0.0, xCache[wi + 1] - x0);
            double f = Math.Clamp((t - w.StartMs) / wDurMs, 0.0, 1.0);
            double prog = Math.Clamp((x0 + wpx * f) / totalPx, 0.0, 1.0);

            // 若尚未唱完當前字，回傳該字瞬時推進速度（比例/秒）；若已在字間停頓，速度歸零保持穩定
            double vel = (t < w.EndMs) ? ((wpx / totalPx) / (wDurMs / 1000.0)) : 0.0;
            return (prog, vel);
        }

        private double[]? BuildWordXCache(LyricLine line, double fontSize, FontWeight weight)
        {
            if (!line.IsWordSynced) return null;
            var cache = new double[line.Words.Count + 1];
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < line.Words.Count; i++)
            {
                cache[i] = MeasureTextWidth(sb.ToString(), fontSize, weight);
                sb.Append(line.Words[i].Text);
            }
            double total = MeasureTextWidth(line.Text, fontSize, weight);
            if (total <= 0.5) return null;
            cache[^1] = total;
            return cache;
        }

        private void UpdateLyricProgressVisual(double progress, bool isWordSynced = false)
        {
            double feather = isWordSynced ? 0.025 : 0.08;
            double threshold = isWordSynced ? 0.0001 : 0.0008;
            double whiteStop = Math.Clamp(progress, 0.0, 1.0);
            double grayStop = Math.Clamp(progress + feather, 0.0, 1.0);

            if (Math.Abs(whiteStop - _lastAppliedWhiteStop) < threshold && _settings.AnimationStyle == LyricAnimationStyle.KaraokeGradient)
                return;

            _lastAppliedWhiteStop = whiteStop;

            switch (_settings.AnimationStyle)
            {
                case LyricAnimationStyle.KaraokeGradient:
                    GradWhiteEnd.Color = System.Windows.Media.Color.FromRgb(255, 255, 255);
                    GradGrayStart.Color = System.Windows.Media.Color.FromArgb(165, 175, 182, 194);
                    GradWhiteEnd.Offset = whiteStop;
                    GradGrayStart.Offset = grayStop;
                    PrimaryLyricText.Opacity = 1.0;

                    if (_multiActiveWhiteEnd != null && _multiActiveGrayStart != null)
                    {
                        _multiActiveWhiteEnd.Offset = whiteStop;
                        _multiActiveGrayStart.Offset = grayStop;
                    }
                    break;

                case LyricAnimationStyle.GlowPulse:
                    GradWhiteEnd.Offset = 1.0;
                    GradGrayStart.Offset = 1.0;
                    GradWhiteEnd.Color = System.Windows.Media.Color.FromRgb(255, 255, 255);
                    PrimaryLyricText.Opacity = 0.78 + 0.22 * Math.Sin(progress * Math.PI);

                    if (_multiActiveWhiteEnd != null && _multiActiveGrayStart != null)
                    {
                        _multiActiveWhiteEnd.Offset = 1.0;
                        _multiActiveGrayStart.Offset = 1.0;
                    }
                    break;

                case LyricAnimationStyle.ClassicClean:
                default:
                    GradWhiteEnd.Offset = 1.0;
                    GradGrayStart.Offset = 1.0;
                    GradWhiteEnd.Color = System.Windows.Media.Color.FromRgb(255, 255, 255);
                    PrimaryLyricText.Opacity = 1.0;

                    if (_multiActiveWhiteEnd != null && _multiActiveGrayStart != null)
                    {
                        _multiActiveWhiteEnd.Offset = 1.0;
                        _multiActiveGrayStart.Offset = 1.0;
                    }
                    break;
            }
        }

        private void TransitionToLyricLine(string newPrimary, string newSecondary)
        {
            string oldPrimary = PrimaryLyricText.Text;

            PrimaryLyricText.Text = newPrimary;
            SecondaryLyricText.Text = newSecondary;

            _primaryTextMeasuredWidth = MeasureTextWidth(newPrimary, _settings.PrimaryFontSize, FontWeights.Bold);
            _secondaryTextMeasuredWidth = MeasureTextWidth(newSecondary, _settings.SecondaryFontSize, FontWeights.SemiBold);

            // 更新 Canvas 內 TextBlock 的精確寬度與垂直置中座標，徹底杜絕文字裁切
            PrimaryLyricText.Width = Math.Ceiling(_primaryTextMeasuredWidth + 4);
            SecondaryLyricText.Width = Math.Ceiling(_secondaryTextMeasuredWidth + 4);
            Canvas.SetTop(PrimaryLyricText, Math.Max(0, (PrimaryMarqueeHost.Height - _settings.PrimaryFontSize * 1.45) / 2.0));
            Canvas.SetTop(SecondaryLyricText, Math.Max(0, (SecondaryMarqueeHost.Height - _settings.SecondaryFontSize * 1.45) / 2.0));

            PrimaryLyricBrush.EndPoint = new System.Windows.Point(Math.Max(1.0, _primaryTextMeasuredWidth), 0);
            _wordXCache = (_activeLineIndex >= 0 && _activeLineIndex < _currentLyrics.Lines.Count && _currentLyrics.Lines[_activeLineIndex].IsWordSynced)
                ? BuildWordXCache(_currentLyrics.Lines[_activeLineIndex], _settings.PrimaryFontSize, FontWeights.Bold)
                : null;

            _lineChangedTick = Environment.TickCount64;
            _primaryScrollOffset = 0;
            _secondaryScrollOffset = 0;
            _lastAppliedWhiteStop = -1;

            if (!_settings.EnableLineSlideAnim)
            {
                LineSlideTransform.Y = 0;
                LyricsStack.Opacity = 1.0;
                return;
            }

            if (!string.IsNullOrWhiteSpace(oldPrimary) && oldPrimary != newPrimary)
            {
                OutgoingPrimaryText.Text = oldPrimary;
                OutgoingPrimaryText.FontSize = _settings.PrimaryFontSize;
                OutgoingLyricsStack.Opacity = 0.72;
                OutgoingSlide.Y = 0;

                var outY = new DoubleAnimation(0, -14, TimeSpan.FromMilliseconds(240))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                var outFade = new DoubleAnimation(0.72, 0.0, TimeSpan.FromMilliseconds(220));
                var outScale = new DoubleAnimation(1.0, 0.94, TimeSpan.FromMilliseconds(240));

                OutgoingSlide.BeginAnimation(TranslateTransform.YProperty, outY);
                OutgoingLyricsStack.BeginAnimation(OpacityProperty, outFade);
                OutgoingScale.BeginAnimation(ScaleTransform.ScaleXProperty, outScale);
                OutgoingScale.BeginAnimation(ScaleTransform.ScaleYProperty, outScale);
            }

            var inY = new DoubleAnimation(14, 0, TimeSpan.FromMilliseconds(280))
            {
                EasingFunction = new QuinticEase { EasingMode = EasingMode.EaseOut }
            };
            var inFade = new DoubleAnimation(0.18, 1.0, TimeSpan.FromMilliseconds(240));
            var inScale = new DoubleAnimation(0.96, 1.0, TimeSpan.FromMilliseconds(280))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };

            LineSlideTransform.BeginAnimation(TranslateTransform.YProperty, inY);
            LyricsStack.BeginAnimation(OpacityProperty, inFade);
            IncomingScale.BeginAnimation(ScaleTransform.ScaleXProperty, inScale);
            IncomingScale.BeginAnimation(ScaleTransform.ScaleYProperty, inScale);
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int WM_HOTKEY = 0x0312;
            if (msg == WM_HOTKEY)
            {
                int id = wParam.ToInt32();
                if (id == Win32AcrylicHelper.HOTKEY_ID)
                {
                    ToggleClickThrough();
                    handled = true;
                }
                else if (id == HOTKEY_OFFSET_LEFT_ID)
                {
                    NudgeCurrentSourceOffset(-10);
                    handled = true;
                }
                else if (id == HOTKEY_OFFSET_RIGHT_ID)
                {
                    NudgeCurrentSourceOffset(10);
                    handled = true;
                }
            }
            return IntPtr.Zero;
        }

        private void StartCppBackend()
        {
            string exeDir = AppDomain.CurrentDomain.BaseDirectory;
            string backendPath = Path.Combine(exeDir, "SmtcReader.exe");

            if (!File.Exists(backendPath))
            {
                TransitionToLyricLine("找不到 SmtcReader.exe 後端程式", "請先執行 build.bat 編譯 C++ 後端與 C# 前端");
                RebuildMultiLineVisuals();
                return;
            }

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = backendPath,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true,
                    StandardOutputEncoding = System.Text.Encoding.UTF8
                };

                _cppBackendProcess = new Process { StartInfo = psi, EnableRaisingEvents = true };
                _cppBackendProcess.OutputDataReceived += CppBackend_OutputDataReceived;
                _cppBackendProcess.Start();
                _cppBackendProcess.BeginOutputReadLine();
            }
            catch (Exception ex)
            {
                TransitionToLyricLine("C++ SMTC 後端啟動失敗", ex.Message);
                RebuildMultiLineVisuals();
            }
        }

        private void CppBackend_OutputDataReceived(object sender, DataReceivedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(e.Data)) return;

            try
            {
                using var doc = JsonDocument.Parse(e.Data);
                var root = doc.RootElement;

                bool active = root.TryGetProperty("active", out var actProp) && actProp.GetBoolean();
                if (!active)
                {
                    Dispatcher.InvokeAsync(() =>
                    {
                        _isPlaying = false;
                        if (_currentTrackKey != "")
                        {
                            _currentTrackKey = "";
                            _rawLyrics = new LyricsResult();
                            _currentLyrics = new LyricsResult();
                            _activeLineIndex = -1;
                            TransitionToLyricLine("Spotify 目前未播放", "播放歌曲後靈動島將自動同步歌詞");
                            RebuildMultiLineVisuals();
                            RecalculateTargetDimensions(immediate: false);
                        }
                    });
                    return;
                }

                string title = root.TryGetProperty("title", out var tProp) ? tProp.GetString() ?? "" : "";
                string artist = root.TryGetProperty("artist", out var aProp) ? aProp.GetString() ?? "" : "";
                string album = root.TryGetProperty("album", out var alProp) ? alProp.GetString() ?? "" : "";
                bool playing = root.TryGetProperty("playing", out var pProp) && pProp.GetBoolean();
                long posMs = root.TryGetProperty("positionMs", out var posProp) ? posProp.GetInt64() : 0;
                long durMs = root.TryGetProperty("durationMs", out var durProp) ? durProp.GetInt64() : 0;

                Dispatcher.InvokeAsync(async () =>
                {
                    _isPlaying = playing;
                    _basePositionMs = posMs;
                    _durationMs = durMs;
                    _lastSyncTick = Environment.TickCount64;

                    string newKey = $"{artist} - {title}";
                    if (newKey != _currentTrackKey && !string.IsNullOrWhiteSpace(title))
                    {
                        _currentTrackKey = newKey;
                        _trackTitle = title;
                        _trackArtist = artist;
                        _activeLineIndex = -1;
                        _rawLyrics = new LyricsResult();
                        _currentLyrics = new LyricsResult();

                        TransitionToLyricLine(title, artist);
                        RebuildMultiLineVisuals();
                        RecalculateTargetDimensions(immediate: false);

                        var fetched = await _lyrics.GetLyricsAsync(title, artist, album, durMs, _settings.ProviderPreference);
                        if (_currentTrackKey == newKey)
                        {
                            _rawLyrics = fetched;
                            _lastAppliedScriptMode = _settings.ScriptMode;
                            _currentLyrics = LyricsProviderBase.CloneWithScript(_rawLyrics, _settings.ScriptMode);
                            if (_currentLyrics.Lines.Count == 0)
                            {
                                TransitionToLyricLine(title, $"{artist} · {(IsEn ? "(no lyrics)" : "(暫無歌詞)")}");
                            }
                            else if (!_currentLyrics.IsSynced)
                            {
                                RebuildPlainLyricsVisuals();
                            }
                            ApplySettingsToUi(animate: true);
                        }
                    }
                });
            }
            catch { }
        }

        private double MeasureTextWidth(string text, double fontSize, FontWeight weight)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            var formatted = new FormattedText(
                text,
                CultureInfo.CurrentUICulture,
                System.Windows.FlowDirection.LeftToRight,
                new Typeface(new System.Windows.Media.FontFamily("Microsoft YaHei UI, Segoe UI"), FontStyles.Normal, weight, FontStretches.Normal),
                fontSize,
                System.Windows.Media.Brushes.White,
                VisualTreeHelper.GetDpi(this).PixelsPerDip);
            return formatted.WidthIncludingTrailingWhitespace;
        }

        // =========================================================================
        // 根據目前顯示行數的所有歌詞寬度實時計算壓克力圓角長方形 / 膠囊目標尺寸
        // =========================================================================
        private void RecalculateTargetDimensions(bool immediate)
        {
            double targetW, targetH, targetR;

            double horizontalChrome = _settings.IsIslandMode ? 112.0 : 56.0;
            bool uncapPlainWidth = !_settings.IsIslandMode && _settings.AutoAdaptiveWidth;

            if (IsPlainScrollMode)
            {
                int effectiveLines = _settings.DisplayMode switch
                {
                    LyricDisplayMode.SingleLine => 1,
                    LyricDisplayMode.TwoLine => 2,
                    _ => Math.Clamp(_settings.MultiLineCount, 1, 9)
                };
                double rowH = Math.Ceiling(_settings.PrimaryFontSize * 1.55);
                double viewportH = effectiveLines * rowH;
                PlainLyricsViewport.Height = viewportH;
                PlainLyricsViewport.MaxHeight = viewportH;
                targetH = viewportH + 22;
                targetR = effectiveLines <= 2 ? targetH / 2.0 : 22.0;

                double minAdaptiveW = 280.0;
                double maxAdaptiveW = uncapPlainWidth
                    ? Math.Max(minAdaptiveW, Math.Max(_settings.MaxAdaptiveWidth, SystemParameters.PrimaryScreenWidth - 40))
                    : Math.Max(minAdaptiveW, _settings.MaxAdaptiveWidth);
                targetW = _settings.AutoAdaptiveWidth
                    ? Math.Clamp(_plainMaxLineWidth + horizontalChrome, minAdaptiveW, maxAdaptiveW)
                    : Math.Clamp(_settings.IslandWidth, minAdaptiveW, maxAdaptiveW);
            }
            else if (_settings.DisplayMode == LyricDisplayMode.MultiLine)
            {
                PlainLyricsViewport.Height = double.NaN;
                PlainLyricsViewport.MaxHeight = double.PositiveInfinity;

                int lineCount = Math.Clamp(_settings.MultiLineCount, 1, 9);
                double primaryLineH = Math.Ceiling(_settings.PrimaryFontSize * 1.68);
                double secondaryLineH = Math.Ceiling(_settings.SecondaryFontSize * 1.65);

                double totalContentH = primaryLineH + Math.Max(0, lineCount - 1) * secondaryLineH + Math.Max(0, lineCount - 1) * 4;
                targetH = lineCount <= 2 ? Math.Max(58, totalContentH + 26) : Math.Max(96, totalContentH + 28);
                // 3 行以上自動呈現現代壓克力圓角長方形 (CornerRadius = 22)，1~2 行則為膠囊圓角
                targetR = lineCount <= 2 ? targetH / 2.0 : 22.0;

                double maxTextW = 180.0;
                var visibleLines = GetVisibleMultiLines();
                for (int i = 0; i < visibleLines.Count; i++)
                {
                    bool isCenter = visibleLines[i].IsActive;
                    double fs = isCenter ? _settings.PrimaryFontSize : _settings.SecondaryFontSize;
                    var fw = isCenter ? FontWeights.Bold : FontWeights.SemiBold;
                    double w = MeasureTextWidth(visibleLines[i].Text, fs, fw);
                    if (w > maxTextW) maxTextW = w;
                }

                double minAdaptiveW = 280.0;
                double maxAdaptiveW = uncapPlainWidth
                    ? Math.Max(minAdaptiveW, Math.Max(_settings.MaxAdaptiveWidth, SystemParameters.PrimaryScreenWidth - 40))
                    : Math.Max(minAdaptiveW, _settings.MaxAdaptiveWidth);

                targetW = _settings.AutoAdaptiveWidth
                    ? Math.Clamp(maxTextW + horizontalChrome, minAdaptiveW, maxAdaptiveW)
                    : Math.Clamp(_settings.IslandWidth, minAdaptiveW, maxAdaptiveW);
            }
            else if (_settings.DisplayMode == LyricDisplayMode.TwoLine)
            {
                PlainLyricsViewport.Height = double.NaN;
                PlainLyricsViewport.MaxHeight = double.PositiveInfinity;

                double pH = Math.Ceiling(_settings.PrimaryFontSize * 1.65);
                double sH = Math.Ceiling(_settings.SecondaryFontSize * 1.7);
                targetH = Math.Max(58, pH + sH + 26);
                targetR = targetH / 2.0;

                if (_settings.AutoAdaptiveWidth)
                {
                    double maxTextW = Math.Max(_primaryTextMeasuredWidth, _secondaryTextMeasuredWidth);
                    double minAdaptiveW = 280.0;
                    double maxAdaptiveW = uncapPlainWidth
                        ? Math.Max(minAdaptiveW, Math.Max(_settings.MaxAdaptiveWidth, SystemParameters.PrimaryScreenWidth - 40))
                        : Math.Max(minAdaptiveW, _settings.MaxAdaptiveWidth);
                    targetW = Math.Clamp(maxTextW + horizontalChrome, minAdaptiveW, maxAdaptiveW);
                }
                else
                {
                    targetW = _settings.IslandWidth;
                }
            }
            else
            {
                PlainLyricsViewport.Height = double.NaN;
                PlainLyricsViewport.MaxHeight = double.PositiveInfinity;

                double pH = Math.Ceiling(_settings.PrimaryFontSize * 1.65);
                targetH = Math.Max(48, pH + 22);
                targetR = targetH / 2.0;

                if (_settings.AutoAdaptiveWidth)
                {
                    double minAdaptiveW = 260.0;
                    double maxAdaptiveW = uncapPlainWidth
                        ? Math.Max(minAdaptiveW, Math.Max(_settings.MaxAdaptiveWidth, SystemParameters.PrimaryScreenWidth - 40))
                        : Math.Max(minAdaptiveW, _settings.MaxAdaptiveWidth);
                    targetW = Math.Clamp(_primaryTextMeasuredWidth + horizontalChrome, minAdaptiveW, maxAdaptiveW);
                }
                else
                {
                    targetW = _settings.IslandWidth;
                }
            }

            RequestIslandMorph(targetW, targetH, targetR, immediate);
        }

        private List<(string Text, bool IsActive)> GetVisibleMultiLines()
        {
            int count = Math.Clamp(_settings.MultiLineCount, 1, 9);
            int beforeCount = (count - 1) / 2;
            int afterCount = count - 1 - beforeCount;
            var list = new List<(string Text, bool IsActive)>(count);

            if (_currentLyrics.Lines.Count == 0)
            {
                for (int offset = -beforeCount; offset <= afterCount; offset++)
                {
                    if (offset == 0)
                        list.Add((PrimaryLyricText.Text, true));
                    else if (offset == 1)
                        list.Add((SecondaryLyricText.Text, false));
                    else
                        list.Add((" ", false));
                }
                return list;
            }

            int centerIdx = Math.Max(0, _activeLineIndex);
            for (int offset = -beforeCount; offset <= afterCount; offset++)
            {
                int idx = centerIdx + offset;
                if (idx >= 0 && idx < _currentLyrics.Lines.Count)
                {
                    list.Add((_currentLyrics.Lines[idx].Text, offset == 0));
                }
                else if (idx == -1 && !string.IsNullOrWhiteSpace(_trackTitle))
                {
                    list.Add(($"{_trackTitle} · {_trackArtist}", false));
                }
                else
                {
                    list.Add((" ", false));
                }
            }
            return list;
        }

        private void RebuildMultiLineVisuals()
        {
            MultiLineContainer.Children.Clear();
            _multiLineBlocks.Clear();
            _multiWordCache.Clear();
            _multiActiveWhiteEnd = null;
            _multiActiveGrayStart = null;
            _multiActiveMarqueeHost = null;
            _multiActiveMarqueeTransform = null;
            _multiActiveMeasuredWidth = 0;
            _multiActiveScrollOffset = 0;

            if (_activeLineIndex >= 0 && _activeLineIndex < _currentLyrics.Lines.Count)
            {
                var activeLine = _currentLyrics.Lines[_activeLineIndex];
                if (activeLine.IsWordSynced)
                {
                    var cache = BuildWordXCache(activeLine, _settings.PrimaryFontSize, FontWeights.Bold);
                    if (cache != null) _multiWordCache[_activeLineIndex] = cache;
                }
            }

            var rows = GetVisibleMultiLines();
            int centerRow = (rows.Count - 1) / 2;

            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                int dist = Math.Abs(i - centerRow);

                if (row.IsActive)
                {
                    double rawW = MeasureTextWidth(row.Text, _settings.PrimaryFontSize, FontWeights.Bold);
                    double lineH = Math.Ceiling(_settings.PrimaryFontSize * 1.68);

                    var host = new Grid
                    {
                        Height = lineH,
                        ClipToBounds = true,
                        Margin = new Thickness(0, 2, 0, 2)
                    };
                    var canvas = new Canvas();
                    var transform = new TranslateTransform(0, 0);

                    var tb = new TextBlock
                    {
                        Text = row.Text,
                        FontFamily = new System.Windows.Media.FontFamily("Microsoft YaHei UI, Segoe UI"),
                        FontSize = _settings.PrimaryFontSize,
                        FontWeight = FontWeights.Bold,
                        TextWrapping = TextWrapping.NoWrap,
                        Width = Math.Ceiling(rawW + 4),
                        RenderTransform = transform
                    };
                    Canvas.SetLeft(tb, 0);
                    Canvas.SetTop(tb, Math.Max(0, (lineH - _settings.PrimaryFontSize * 1.45) / 2.0));

                    var grad = new LinearGradientBrush
                    {
                        MappingMode = BrushMappingMode.Absolute,
                        StartPoint = new System.Windows.Point(0, 0),
                        EndPoint = new System.Windows.Point(Math.Max(1.0, rawW), 0)
                    };
                    _multiActiveWhiteEnd = new GradientStop(System.Windows.Media.Color.FromRgb(255, 255, 255), 0.0);
                    _multiActiveGrayStart = new GradientStop(System.Windows.Media.Color.FromArgb(165, 175, 182, 194), 0.06);
                    grad.GradientStops.Add(_multiActiveWhiteEnd);
                    grad.GradientStops.Add(_multiActiveGrayStart);
                    grad.GradientStops.Add(new GradientStop(System.Windows.Media.Color.FromArgb(165, 175, 182, 194), 1.0));
                    tb.Foreground = grad;

                    canvas.Children.Add(tb);
                    host.Children.Add(canvas);

                    if (_settings.EnableLineSlideAnim)
                    {
                        host.Opacity = 0.25;
                        var slide = new TranslateTransform(0, 8);
                        host.RenderTransform = slide;
                        slide.BeginAnimation(TranslateTransform.YProperty,
                            new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(220))
                            {
                                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                            });
                        host.BeginAnimation(OpacityProperty, new DoubleAnimation(0.25, 1.0, TimeSpan.FromMilliseconds(200)));
                    }

                    _multiActiveMarqueeHost = host;
                    _multiActiveMarqueeTransform = transform;
                    _multiActiveMeasuredWidth = rawW;
                    _multiLineBlocks.Add(tb);
                    MultiLineContainer.Children.Add(host);
                }
                else
                {
                    var tb = new TextBlock
                    {
                        Text = row.Text,
                        FontFamily = new System.Windows.Media.FontFamily("Microsoft YaHei UI, Segoe UI"),
                        FontSize = _settings.SecondaryFontSize,
                        FontWeight = FontWeights.SemiBold,
                        TextAlignment = TextAlignment.Center,
                        HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                        TextTrimming = (!_settings.IsIslandMode && _settings.AutoAdaptiveWidth) ? TextTrimming.None : TextTrimming.CharacterEllipsis,
                        Margin = new Thickness(8, 2, 8, 2)
                    };
                    byte alpha = (byte)Math.Clamp(185 - dist * 38, 65, 185);
                    tb.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromArgb(alpha, 0xB4, 0xBA, 0xC6));

                    _multiLineBlocks.Add(tb);
                    MultiLineContainer.Children.Add(tb);
                }
            }
        }

        public void ApplySettingsToUi(bool animate = true)
        {
            if (_rawLyrics.Lines.Count > 0 && _lastAppliedScriptMode != _settings.ScriptMode)
            {
                _lastAppliedScriptMode = _settings.ScriptMode;
                _currentLyrics = LyricsProviderBase.CloneWithScript(_rawLyrics, _settings.ScriptMode);
                if (_activeLineIndex >= 0 && _activeLineIndex < _currentLyrics.Lines.Count)
                {
                    PrimaryLyricText.Text = _currentLyrics.Lines[_activeLineIndex].Text;
                    SecondaryLyricText.Text = (_activeLineIndex + 1 < _currentLyrics.Lines.Count)
                        ? _currentLyrics.Lines[_activeLineIndex + 1].Text
                        : $"{_trackTitle} · {_trackArtist}";
                }
            }

            PrimaryLyricText.FontSize = _settings.PrimaryFontSize;
            SecondaryLyricText.FontSize = _settings.SecondaryFontSize;
            PrimaryMarqueeHost.Height = Math.Ceiling(_settings.PrimaryFontSize * 1.65);
            SecondaryMarqueeHost.Height = Math.Ceiling(_settings.SecondaryFontSize * 1.7);

            _primaryTextMeasuredWidth = MeasureTextWidth(PrimaryLyricText.Text, _settings.PrimaryFontSize, FontWeights.Bold);
            _secondaryTextMeasuredWidth = MeasureTextWidth(SecondaryLyricText.Text, _settings.SecondaryFontSize, FontWeights.SemiBold);

            PrimaryLyricText.Width = Math.Ceiling(_primaryTextMeasuredWidth + 4);
            SecondaryLyricText.Width = Math.Ceiling(_secondaryTextMeasuredWidth + 4);
            Canvas.SetTop(PrimaryLyricText, Math.Max(0, (PrimaryMarqueeHost.Height - _settings.PrimaryFontSize * 1.45) / 2.0));
            Canvas.SetTop(SecondaryLyricText, Math.Max(0, (SecondaryMarqueeHost.Height - _settings.SecondaryFontSize * 1.45) / 2.0));

            PrimaryLyricBrush.EndPoint = new System.Windows.Point(Math.Max(1.0, _primaryTextMeasuredWidth), 0);

            bool isPlain = IsPlainScrollMode;
            bool isMulti = !isPlain && _settings.DisplayMode == LyricDisplayMode.MultiLine;
            bool isTwo = !isPlain && _settings.DisplayMode == LyricDisplayMode.TwoLine;

            CompactLyricsViewport.Visibility = (!isPlain && !isMulti) ? Visibility.Visible : Visibility.Collapsed;
            MultiLineViewport.Visibility = isMulti ? Visibility.Visible : Visibility.Collapsed;
            PlainLyricsViewport.Visibility = isPlain ? Visibility.Visible : Visibility.Collapsed;
            SecondaryMarqueeHost.Visibility = isTwo ? Visibility.Visible : Visibility.Collapsed;

            LeftIndicator.VerticalAlignment = (isPlain || (isMulti && _settings.MultiLineCount > 2)) ? VerticalAlignment.Top : VerticalAlignment.Center;
            LeftIndicator.Margin = (isPlain || (isMulti && _settings.MultiLineCount > 2)) ? new Thickness(0, 4, 0, 0) : new Thickness(0);
            HoverControls.VerticalAlignment = (isPlain || (isMulti && _settings.MultiLineCount > 2)) ? VerticalAlignment.Top : VerticalAlignment.Center;
            HoverControls.Margin = (isPlain || (isMulti && _settings.MultiLineCount > 2)) ? new Thickness(0, 4, 0, 0) : new Thickness(0);

            BtnLineModeCycle.Content = _settings.DisplayMode switch
            {
                LyricDisplayMode.SingleLine => IsEn ? "Single" : "單行",
                LyricDisplayMode.TwoLine => IsEn ? "Two" : "雙行",
                _ => IsEn ? $"{_settings.MultiLineCount}L" : $"{_settings.MultiLineCount}行"
            };
            BtnLineModeCycle.ToolTip = IsEn ? "Switch Single / Two / Multi" : "切換 單行 / 雙行 / 多行";
            BtnModeToggle.ToolTip = IsEn ? "Switch Island / Plain Lyrics" : "切換 靈動島 / 純歌詞";

            if (isPlain)
            {
                RebuildPlainLyricsVisuals();
            }
            else if (isMulti)
            {
                RebuildMultiLineVisuals();
            }

            if (_settings.IsIslandMode)
            {
                double opacity01 = Math.Clamp(1.0 - _settings.AcrylicTransparency, 0.04, 0.96);
                bool isLiquidGlass = _settings.MaterialStyle == BackdropMaterialStyle.LiquidGlass;

                if (isLiquidGlass)
                {
                    double hi = Math.Clamp(_settings.LiquidGlassHighlight, 0.0, 1.0);
                    // 降低霧濁底色，讓即時水滴折射層與 DWM 背景模糊透出，配合多層高光/焦散呈現厚玻璃折射感
                    byte topAlpha = (byte)Math.Clamp((int)Math.Round(opacity01 * 115 + 14), 12, 165);
                    byte midAlpha = (byte)Math.Clamp((int)Math.Round(opacity01 * 132 + 12), 14, 178);
                    byte botAlpha = (byte)Math.Clamp((int)Math.Round(opacity01 * 155 + 14), 18, 196);

                    var bg = new LinearGradientBrush
                    {
                        StartPoint = new System.Windows.Point(0.2, 0),
                        EndPoint = new System.Windows.Point(0.8, 1)
                    };
                    bg.GradientStops.Add(new GradientStop(System.Windows.Media.Color.FromArgb(topAlpha, 0x26, 0x2A, 0x36), 0.0));
                    bg.GradientStops.Add(new GradientStop(System.Windows.Media.Color.FromArgb(midAlpha, 0x15, 0x18, 0x22), 0.48));
                    bg.GradientStops.Add(new GradientStop(System.Windows.Media.Color.FromArgb(botAlpha, 0x0C, 0x0F, 0x17), 1.0));
                    IslandBorder.Background = bg;

                    // 菲涅爾高光外框：左上銳利白光、中段收暗、右下冰藍回光
                    byte rimTop = (byte)Math.Clamp((int)Math.Round(105 + hi * 115), 60, 235);
                    byte rimUpper = (byte)Math.Clamp((int)Math.Round(34 + hi * 38), 18, 90);
                    byte rimBot = (byte)Math.Clamp((int)Math.Round(55 + hi * 80), 30, 165);
                    var borderBrush = new LinearGradientBrush
                    {
                        StartPoint = new System.Windows.Point(0, 0),
                        EndPoint = new System.Windows.Point(1, 1)
                    };
                    borderBrush.GradientStops.Add(new GradientStop(System.Windows.Media.Color.FromArgb(rimTop, 255, 252, 255), 0.0));
                    borderBrush.GradientStops.Add(new GradientStop(System.Windows.Media.Color.FromArgb(rimUpper, 255, 255, 255), 0.28));
                    borderBrush.GradientStops.Add(new GradientStop(System.Windows.Media.Color.FromArgb(18, 200, 220, 255), 0.56));
                    borderBrush.GradientStops.Add(new GradientStop(System.Windows.Media.Color.FromArgb(rimBot, 198, 226, 255), 1.0));
                    IslandBorder.BorderBrush = borderBrush;

                    LiquidGlassSpecularLayer.Visibility = Visibility.Visible;
                    LiquidGlassSpecularLayer.Opacity = 0.35 + hi * 0.65;
                    LiquidGlassRefractionImage.Visibility = Visibility.Visible;
                    _glassRefraction.SetEnabled(this, true);
                    _glassRefractionTimer?.Start();
                    UpdateLiquidGlassRefractionFrame();
                }
                else
                {
                    _glassRefractionTimer?.Stop();
                    _glassRefraction.SetEnabled(this, false);
                    LiquidGlassRefractionImage.Visibility = Visibility.Collapsed;
                    LiquidGlassRefractionImage.Source = null;
                    byte topAlpha = (byte)Math.Clamp((int)Math.Round(opacity01 * 215), 10, 235);
                    byte botAlpha = (byte)Math.Clamp((int)Math.Round(opacity01 * 240), 14, 248);

                    var brush = new LinearGradientBrush
                    {
                        StartPoint = new System.Windows.Point(0.5, 0),
                        EndPoint = new System.Windows.Point(0.5, 1)
                    };
                    brush.GradientStops.Add(new GradientStop(System.Windows.Media.Color.FromArgb(topAlpha, 0x16, 0x16, 0x1B), 0.0));
                    brush.GradientStops.Add(new GradientStop(System.Windows.Media.Color.FromArgb(botAlpha, 0x0D, 0x0D, 0x11), 1.0));
                    IslandBorder.Background = brush;

                    var stdBorder = new LinearGradientBrush
                    {
                        StartPoint = new System.Windows.Point(0.5, 0),
                        EndPoint = new System.Windows.Point(0.5, 1)
                    };
                    stdBorder.GradientStops.Add(new GradientStop(System.Windows.Media.Color.FromArgb(0x48, 255, 255, 255), 0.0));
                    stdBorder.GradientStops.Add(new GradientStop(System.Windows.Media.Color.FromArgb(0x16, 255, 255, 255), 1.0));
                    IslandBorder.BorderBrush = stdBorder;
                    LiquidGlassSpecularLayer.Visibility = Visibility.Collapsed;
                }

                IslandBorder.BorderThickness = new Thickness(1);
                InnerEdgeBlurRim.Visibility = _settings.EdgeBlurRadius > 0 ? Visibility.Visible : Visibility.Collapsed;
                InnerEdgeBlurRim.Opacity = Math.Clamp(_settings.EdgeBlurRadius / 24.0, 0.0, 1.0);
                LeftIndicator.Visibility = Visibility.Visible;
                BtnModeToggle.Content = IsEn ? "Island" : "島/純";
            }
            else
            {
                IslandBorder.Background = System.Windows.Media.Brushes.Transparent;
                IslandBorder.BorderThickness = new Thickness(0);
                LiquidGlassSpecularLayer.Visibility = Visibility.Collapsed;
                LiquidGlassRefractionImage.Visibility = Visibility.Collapsed;
                LiquidGlassRefractionImage.Source = null;
                _glassRefractionTimer?.Stop();
                _glassRefraction.SetEnabled(this, false);
                InnerEdgeBlurRim.Visibility = Visibility.Collapsed;
                LeftIndicator.Visibility = Visibility.Collapsed;
                BtnModeToggle.Content = IsEn ? "Plain" : "純/島";
            }

            if (_lastTrayLanguage != _settings.Language && _trayIcon != null)
            {
                RebuildTrayMenu();
            }

            Win32AcrylicHelper.SetClickThrough(this, _settings.IsLocked);
            if (_settings.IsLocked)
            {
                HoverControls.Opacity = 0;
                HoverControls.IsHitTestVisible = false;
            }

            _lastAppliedWhiteStop = -1;
            _wordXCache = null;
            _multiWordCache.Clear();
            if (_activeLineIndex >= 0 && _activeLineIndex < _currentLyrics.Lines.Count && _currentLyrics.Lines[_activeLineIndex].IsWordSynced)
            {
                var c = BuildWordXCache(_currentLyrics.Lines[_activeLineIndex], _settings.PrimaryFontSize, FontWeights.Bold);
                _wordXCache = c;
                if (c != null) _multiWordCache[_activeLineIndex] = c;
            }
            _lastMaskPxW = -2;
            ApplyRefreshRateTimers();
            RecalculateTargetDimensions(immediate: !animate);
        }

        private void ToggleClickThrough()
        {
            _settings.IsLocked = !_settings.IsLocked;
            _settings.Save();
            Win32AcrylicHelper.SetClickThrough(this, _settings.IsLocked);
            _settingsWindow?.SyncExternalState();

            if (_settings.IsLocked)
            {
                HoverControls.Opacity = 0;
                HoverControls.IsHitTestVisible = false;
                _trayIcon?.ShowBalloonTip(1500, "歌詞已鎖定穿透", "已儲存至 config.json · 按 Ctrl + Alt + L 解鎖", ToolTipIcon.Info);
            }
            else
            {
                _trayIcon?.ShowBalloonTip(1500, "歌詞已解鎖", "現在可拖曳移動或調整設定", ToolTipIcon.Info);
            }
        }

        private void OpenSettingsWindow()
        {
            if (_settingsWindow != null && _settingsWindow.IsLoaded)
            {
                _settingsWindow.Show();
                if (_settingsWindow.WindowState == WindowState.Minimized)
                    _settingsWindow.WindowState = WindowState.Normal;
                _settingsWindow.Activate();
                return;
            }

            _settingsWindow = new SettingsWindow(_settings, () => ApplySettingsToUi(animate: true), _lyrics.QishuiInstaller);
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            _settingsWindow.Show();
            _settingsWindow.Activate();
        }

        private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (!_lyrics.HasAnyHealthySource && !_isProbing && string.IsNullOrEmpty(_currentTrackKey))
            {
                StartBackgroundProbe();
            }
            if (!_settings.IsLocked && e.ButtonState == MouseButtonState.Pressed)
            {
                _isDraggingWindow = true;
                try
                {
                    DragMove();
                }
                finally
                {
                    _isDraggingWindow = false;
                    _anchorCenterX = Left + Width / 2.0;
                    _settings.WindowCenterX = _anchorCenterX;
                    _settings.WindowTop = Top;
                    _settings.Save();
                }
            }
        }

        private void Window_MouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (_settings.IsLocked) return;
            if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                double delta = e.Delta > 0 ? 0.5 : -0.5;
                _settings.PrimaryFontSize = Math.Clamp(Math.Round(_settings.PrimaryFontSize + delta, 1), 12.0, 32.0);
                _settings.SecondaryFontSize = Math.Clamp(Math.Round(_settings.SecondaryFontSize + delta * 0.75, 1), 10.0, 24.0);
                _settings.Save();
                _settingsWindow?.SyncExternalState();
                ApplySettingsToUi(animate: true);
                e.Handled = true;
            }
        }

        private void Window_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (_settings.IsLocked) return;
            HoverControls.IsHitTestVisible = true;
            HoverControls.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(160)));
        }

        private void Window_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
        {
            HoverControls.IsHitTestVisible = false;
            HoverControls.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(200)));
        }

        private void BtnLineModeCycle_Click(object sender, RoutedEventArgs e)
        {
            _settings.DisplayMode = _settings.DisplayMode switch
            {
                LyricDisplayMode.SingleLine => LyricDisplayMode.TwoLine,
                LyricDisplayMode.TwoLine => LyricDisplayMode.MultiLine,
                _ => LyricDisplayMode.SingleLine
            };
            _settings.Save();
            _settingsWindow?.SyncExternalState();
            ApplySettingsToUi(animate: true);
        }

        private void BtnModeToggle_Click(object sender, RoutedEventArgs e)
        {
            _settings.IsIslandMode = !_settings.IsIslandMode;
            _settings.Save();
            _settingsWindow?.SyncExternalState();
            ApplySettingsToUi(animate: true);
        }

        private void BtnLock_Click(object sender, RoutedEventArgs e)
        {
            ToggleClickThrough();
        }

        private void BtnSettings_Click(object sender, RoutedEventArgs e)
        {
            OpenSettingsWindow();
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            Hide();
        }

        private void SetupTrayIcon()
        {
            _trayIcon = new NotifyIcon
            {
                Icon = SystemIcons.Application,
                Visible = true,
                Text = "Spotify Lyrics Overlay"
            };
            RebuildTrayMenu();
            _trayIcon.DoubleClick += (_, _) => OpenSettingsWindow();
        }

        private void RebuildTrayMenu()
        {
            if (_trayIcon == null) return;
            _lastTrayLanguage = _settings.Language;

            var menu = new ContextMenuStrip();
            menu.Items.Add(IsEn ? "Open Settings" : "開啟設定 UI", null, (_, _) => OpenSettingsWindow());
            menu.Items.Add(IsEn ? "Show / Hide" : "顯示 / 隱藏視窗", null, (_, _) => { if (IsVisible) Hide(); else Show(); });
            menu.Items.Add(new ToolStripSeparator());

            var lineMenu = new ToolStripMenuItem(IsEn ? "Display Lines" : "切換顯示行數");
            void SetMode(LyricDisplayMode mode)
            {
                _settings.DisplayMode = mode;
                _settings.Save();
                _settingsWindow?.SyncExternalState();
                ApplySettingsToUi(animate: true);
                RebuildTrayMenu();
            }
            var itemSingle = new ToolStripMenuItem(IsEn ? "Single" : "單行", null, (_, _) => SetMode(LyricDisplayMode.SingleLine))
            {
                Checked = _settings.DisplayMode == LyricDisplayMode.SingleLine
            };
            var itemTwo = new ToolStripMenuItem(IsEn ? "Two" : "雙行", null, (_, _) => SetMode(LyricDisplayMode.TwoLine))
            {
                Checked = _settings.DisplayMode == LyricDisplayMode.TwoLine
            };
            var itemMulti = new ToolStripMenuItem(IsEn ? "Multi" : "多行", null, (_, _) => SetMode(LyricDisplayMode.MultiLine))
            {
                Checked = _settings.DisplayMode == LyricDisplayMode.MultiLine
            };
            lineMenu.DropDownItems.Add(itemSingle);
            lineMenu.DropDownItems.Add(itemTwo);
            lineMenu.DropDownItems.Add(itemMulti);
            menu.Items.Add(lineMenu);

            menu.Items.Add(IsEn ? "Toggle Island / Plain" : "切換 靈動島 / 純歌詞", null, (_, _) =>
            {
                _settings.IsIslandMode = !_settings.IsIslandMode;
                _settings.Save();
                _settingsWindow?.SyncExternalState();
                ApplySettingsToUi(animate: true);
            });
            menu.Items.Add(IsEn ? "Lock / Unlock (Ctrl+Alt+L)" : "鎖定 / 解鎖滑鼠穿透 (Ctrl+Alt+L)", null, (_, _) => ToggleClickThrough());
            menu.Items.Add(IsEn ? "Reset Position" : "重置視窗位置至螢幕頂部中央", null, (_, _) => PositionAtTopCenter());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(IsEn ? "Exit" : "退出", null, (_, _) => System.Windows.Application.Current.Shutdown());

            _trayIcon.Text = "Spotify Lyrics Overlay";
            _trayIcon.ContextMenuStrip = menu;
        }

        private void ApplyRefreshRateTimers()
        {
            int hz = _settings.GetEffectiveRefreshRateHz();
            var interval = TimeSpan.FromMilliseconds(Math.Max(4.0, 1000.0 / hz));
            _lyricsRenderTimer.Interval = interval;
            _islandPhysicsTimer.Interval = interval;
            if (_glassRefractionTimer != null)
                _glassRefractionTimer.Interval = interval;
        }

        private void GlassRefractionTimer_Tick(object? sender, EventArgs e)
        {
            UpdateLiquidGlassRefractionFrame();
        }

        private void UpdateLiquidGlassRefractionFrame(bool forceRefresh = false)
        {
            if (!_settings.IsIslandMode || _settings.MaterialStyle != BackdropMaterialStyle.LiquidGlass)
                return;
            if (Visibility != Visibility.Visible || WindowState == WindowState.Minimized)
                return;

            double blur01 = Math.Clamp(_settings.EdgeBlurRadius / 24.0, 0.0, 1.0);

            // 一般模式：形變動畫期間不重算高負載 LUT，改依液態玻璃模糊度平滑調整過渡透明度
            if (_isIslandMorphing && !_settings.HighPerfRealtimeMorphRefraction)
            {
                double morphMinOpacity = 0.16 + blur01 * 0.44;
                _refractionOpacityCur += (morphMinOpacity - _refractionOpacityCur) * 0.18;
                LiquidGlassRefractionImage.Opacity = _refractionOpacityCur;
                return;
            }

            double radius = IslandBorder.CornerRadius.TopLeft;
            if (_glassRefraction.Update(
                this,
                radius,
                _settings.LiquidGlassHighlight,
                _settings.LiquidGlassThickness,
                _settings.LiquidGlassDistortion,
                _settings.LiquidGlassDispersion,
                blur01,
                insetDip: 0.0,
                darkTint: true,
                forceRefresh: forceRefresh))
            {
                if (!ReferenceEquals(LiquidGlassRefractionImage.Source, _glassRefraction.Output))
                {
                    LiquidGlassRefractionImage.Source = _glassRefraction.Output;
                }
            }
            if (_refractionOpacityCur < 0.995)
            {
                _refractionOpacityCur += (1.0 - _refractionOpacityCur) * 0.24;
                if (_refractionOpacityCur > 0.995) _refractionOpacityCur = 1.0;
                LiquidGlassRefractionImage.Opacity = _refractionOpacityCur;
            }
        }

        private void MainWindow_Closed(object? sender, EventArgs e)
        {
            _lyricsRenderTimer.Stop();
            _islandPhysicsTimer.Stop();
            _glassRefractionTimer?.Stop();
            _glassRefraction.Dispose();
            _audioMonitor.Dispose();
            _lyrics.Dispose();

            var helper = new WindowInteropHelper(this);
            Win32AcrylicHelper.UnregisterHotKey(helper.Handle, Win32AcrylicHelper.HOTKEY_ID);
            Win32AcrylicHelper.UnregisterHotKey(helper.Handle, HOTKEY_OFFSET_LEFT_ID);
            Win32AcrylicHelper.UnregisterHotKey(helper.Handle, HOTKEY_OFFSET_RIGHT_ID);

            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
            }

            try
            {
                if (_cppBackendProcess != null && !_cppBackendProcess.HasExited)
                {
                    _cppBackendProcess.Kill(true);
                }
            }
            catch { }
        }
    }
}