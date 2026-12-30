using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace SpotifyLyricsIsland
{
    internal static class Win32AcrylicHelper
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct DWM_BLURBEHIND
        {
            public uint dwFlags;
            [MarshalAs(UnmanagedType.Bool)]
            public bool fEnable;
            public IntPtr hRgnBlur;
            [MarshalAs(UnmanagedType.Bool)]
            public bool fTransitionOnMaximized;
        }

        private const uint DWM_BB_ENABLE = 0x00000001;
        private const uint DWM_BB_BLURREGION = 0x00000002;
        private const uint DWM_BB_TRANSITIONONMAXIMIZED = 0x00000004;

        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWA_BORDER_COLOR = 34;
        private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
        private const uint DWMWA_COLOR_NONE = 0xFFFFFFFE;

        [DllImport("dwmapi.dll")]
        private static extern int DwmEnableBlurBehindWindow(IntPtr hwnd, ref DWM_BLURBEHIND pBlurBehind);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref uint attrValue, int attrSize);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int cx, int cy);

        [DllImport("user32.dll")]
        private static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_TOOLWINDOW = 0x00000080;

        [DllImport("user32.dll")]
        public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll")]
        public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        public const int HOTKEY_ID = 9001;
        public const uint MOD_ALT = 0x0001;
        public const uint MOD_CONTROL = 0x0002;
        public const uint VK_L = 0x4C;

        private static IntPtr _configuredHwnd = IntPtr.Zero;

        public static void EnsureDwmBaseAttributes(Window window)
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero || hwnd == _configuredHwnd) return;

            try
            {
                int backdropNone = 1; // DWMSBT_NONE
                DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdropNone, sizeof(int));

                int cornerDoNotRound = 1; // DWMWCP_DONOTROUND
                DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerDoNotRound, sizeof(int));

                uint borderNone = DWMWA_COLOR_NONE;
                DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref borderNone, sizeof(uint));

                _configuredHwnd = hwnd;
            }
            catch { }
        }

        private static IntPtr CreateRoundedRegion(Window window, double widthDip, double heightDip, double cornerRadiusDip)
        {
            var dpi = VisualTreeHelper.GetDpi(window);
            int widthPx = Math.Max(1, (int)Math.Round(widthDip * dpi.DpiScaleX));
            int heightPx = Math.Max(1, (int)Math.Round(heightDip * dpi.DpiScaleY));

            int diameterX = Math.Min((int)Math.Round(cornerRadiusDip * 2.0 * dpi.DpiScaleX), widthPx);
            int diameterY = Math.Min((int)Math.Round(cornerRadiusDip * 2.0 * dpi.DpiScaleY), heightPx);

            return CreateRoundRectRgn(0, 0, widthPx, heightPx, diameterX, diameterY);
        }

        public static void ApplyMaskedRoundedBlur(Window window, double widthDip, double heightDip, double cornerRadiusDip, bool updateDwmBlur = true)
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero || widthDip <= 0 || heightDip <= 0) return;

            EnsureDwmBaseAttributes(window);

            if (updateDwmBlur)
            {
                IntPtr blurRgn = CreateRoundedRegion(window, widthDip, heightDip, cornerRadiusDip);
                if (blurRgn != IntPtr.Zero)
                {
                    var bb = new DWM_BLURBEHIND
                    {
                        dwFlags = DWM_BB_ENABLE | DWM_BB_BLURREGION | DWM_BB_TRANSITIONONMAXIMIZED,
                        fEnable = true,
                        hRgnBlur = blurRgn,
                        fTransitionOnMaximized = false
                    };
                    DwmEnableBlurBehindWindow(hwnd, ref bb);
                    DeleteObject(blurRgn);
                }
            }

            IntPtr winRgn = CreateRoundedRegion(window, widthDip, heightDip, cornerRadiusDip);
            if (winRgn != IntPtr.Zero)
            {
                if (SetWindowRgn(hwnd, winRgn, false) == 0)
                {
                    DeleteObject(winRgn);
                }
            }
        }

        public static void DisableBlurAndMask(Window window)
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            var bb = new DWM_BLURBEHIND
            {
                dwFlags = DWM_BB_ENABLE | DWM_BB_BLURREGION,
                fEnable = false,
                hRgnBlur = IntPtr.Zero
            };
            DwmEnableBlurBehindWindow(hwnd, ref bb);

            SetWindowRgn(hwnd, IntPtr.Zero, true);
        }

        public static int GetCurrentDisplayRefreshRateHz()
        {
            try
            {
                var dm = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
                if (EnumDisplaySettings(null, ENUM_CURRENT_SETTINGS, ref dm) && dm.dmDisplayFrequency >= 24 && dm.dmDisplayFrequency <= 500)
                {
                    return dm.dmDisplayFrequency;
                }
            }
            catch { }
            return 60;
        }

        private const int ENUM_CURRENT_SETTINGS = -1;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct DEVMODE
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string dmDeviceName;
            public short dmSpecVersion;
            public short dmDriverVersion;
            public short dmSize;
            public short dmDriverExtra;
            public int dmFields;
            public int dmPositionX;
            public int dmPositionY;
            public int dmDisplayOrientation;
            public int dmDisplayFixedOutput;
            public short dmColor;
            public short dmDuplex;
            public short dmYResolution;
            public short dmTTOption;
            public short dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string dmFormName;
            public short dmLogPixels;
            public int dmBitsPerPel;
            public int dmPelsWidth;
            public int dmPelsHeight;
            public int dmDisplayFlags;
            public int dmDisplayFrequency;
            public int dmICMMethod;
            public int dmICMIntent;
            public int dmMediaType;
            public int dmDitherType;
            public int dmReserved1;
            public int dmReserved2;
            public int dmPanningWidth;
            public int dmPanningHeight;
        }

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool EnumDisplaySettings(string? lpszDeviceName, int iModeNum, ref DEVMODE lpDevMode);

        public static void SetClickThrough(Window window, bool enable)
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            int extendedStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
            if (enable)
            {
                SetWindowLong(hwnd, GWL_EXSTYLE, extendedStyle | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW);
            }
            else
            {
                SetWindowLong(hwnd, GWL_EXSTYLE, (extendedStyle & ~WS_EX_TRANSPARENT) | WS_EX_TOOLWINDOW);
            }
        }
    }

    // =========================================================================
    // Windows DirectX 單一程式 GPU 偏好設定（HKCU，免管理員權限，重啟後生效）
    // =========================================================================
    internal static class GpuPreferenceHelper
    {
        private const string DirectXPrefsKey = @"Software\Microsoft\DirectX\UserGpuPreferences";
        private const string DisplayClassKey = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";

        public static void Apply(GpuRenderPreference pref)
        {
            try
            {
                string? exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath)) return;

                using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(DirectXPrefsKey, writable: true);
                if (key == null) return;

                switch (pref)
                {
                    case GpuRenderPreference.PowerSaving:
                        key.SetValue(exePath, "GpuPreference=1;", Microsoft.Win32.RegistryValueKind.String);
                        break;
                    case GpuRenderPreference.HighPerformance:
                        key.SetValue(exePath, "GpuPreference=2;", Microsoft.Win32.RegistryValueKind.String);
                        break;
                    default:
                        if (key.GetValue(exePath) != null)
                            key.DeleteValue(exePath, throwOnMissingValue: false);
                        break;
                }
            }
            catch { }
        }

        public static System.Collections.Generic.List<string> GetInstalledGpuNames()
        {
            var result = new System.Collections.Generic.List<string>();
            try
            {
                using var root = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(DisplayClassKey);
                if (root == null) return result;

                foreach (string subName in root.GetSubKeyNames())
                {
                    if (subName.Length != 4) continue;
                    using var sub = root.OpenSubKey(subName);
                    string? desc = sub?.GetValue("DriverDesc") as string;
                    if (string.IsNullOrWhiteSpace(desc)) continue;
                    if (desc.Contains("Basic Display", StringComparison.OrdinalIgnoreCase)) continue;
                    if (desc.Contains("Indirect", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!result.Contains(desc)) result.Add(desc);
                }
            }
            catch { }
            return result;
        }
    }

    // =========================================================================
    // Windows Core Audio 即時媒體音量與音訊峰值偵測器 (零外部依賴)
    // =========================================================================
    internal sealed class AudioVolumeMonitor : IDisposable
    {
        private IMMDeviceEnumerator? _enumerator;
        private IMMDevice? _defaultDevice;
        private IAudioMeterInformation? _masterMeter;
        private IAudioEndpointVolume? _endpointVolume;
        private IAudioMeterInformation? _spotifySessionMeter;
        private ISimpleAudioVolume? _spotifySessionVolume;
        private long _lastDeviceRefreshTick;
        private long _lastSessionScanTick;

        public (float Peak, float Volume, bool IsMuted) Sample()
        {
            long now = Environment.TickCount64;
            if (_defaultDevice == null || (now - _lastDeviceRefreshTick) > 3000)
            {
                _lastDeviceRefreshTick = now;
                RefreshDefaultDevice();
            }

            if (_defaultDevice != null && (_spotifySessionMeter == null || (now - _lastSessionScanTick) > 2000))
            {
                _lastSessionScanTick = now;
                RefreshSpotifySession();
            }

            float masterVol = 0.5f;
            bool isMuted = false;

            try
            {
                if (_endpointVolume != null)
                {
                    _endpointVolume.GetMute(out isMuted);
                    _endpointVolume.GetMasterVolumeLevelScalar(out masterVol);
                }
            }
            catch
            {
                _defaultDevice = null;
            }

            if (isMuted || masterVol <= 0.001f)
                return (0f, 0f, true);

            float peak = 0f;
            float effectiveVol = masterVol;

            try
            {
                if (_spotifySessionMeter != null)
                {
                    _spotifySessionMeter.GetPeakValue(out peak);
                    if (_spotifySessionVolume != null)
                    {
                        _spotifySessionVolume.GetMute(out bool sessionMute);
                        if (sessionMute) return (0f, 0f, true);
                        _spotifySessionVolume.GetMasterVolume(out float sessionVol);
                        effectiveVol = masterVol * sessionVol;
                    }
                }
                else if (_masterMeter != null)
                {
                    _masterMeter.GetPeakValue(out peak);
                }
            }
            catch
            {
                _spotifySessionMeter = null;
                _spotifySessionVolume = null;
            }

            return (Math.Clamp(peak, 0f, 1f), Math.Clamp(effectiveVol, 0f, 1f), false);
        }

        private void RefreshDefaultDevice()
        {
            ReleaseComObjects();
            try
            {
                var type = Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"));
                if (type == null) return;
                _enumerator = Activator.CreateInstance(type) as IMMDeviceEnumerator;
                if (_enumerator == null) return;

                int hr = _enumerator.GetDefaultAudioEndpoint(0 /* eRender */, 1 /* eMultimedia */, out _defaultDevice);
                if (hr != 0 || _defaultDevice == null) return;

                Guid iidMeter = typeof(IAudioMeterInformation).GUID;
                _defaultDevice.Activate(ref iidMeter, 0x17, IntPtr.Zero, out object meterObj);
                _masterMeter = meterObj as IAudioMeterInformation;

                Guid iidVol = typeof(IAudioEndpointVolume).GUID;
                _defaultDevice.Activate(ref iidVol, 0x17, IntPtr.Zero, out object volObj);
                _endpointVolume = volObj as IAudioEndpointVolume;
            }
            catch { }
        }

        private void RefreshSpotifySession()
        {
            if (_spotifySessionMeter != null)
            {
                Marshal.ReleaseComObject(_spotifySessionMeter);
                _spotifySessionMeter = null;
            }
            if (_spotifySessionVolume != null)
            {
                Marshal.ReleaseComObject(_spotifySessionVolume);
                _spotifySessionVolume = null;
            }

            if (_defaultDevice == null) return;

            IAudioSessionManager2? sessionMgr = null;
            IAudioSessionEnumerator? sessionEnum = null;
            try
            {
                Guid iidMgr = typeof(IAudioSessionManager2).GUID;
                _defaultDevice.Activate(ref iidMgr, 0x17, IntPtr.Zero, out object mgrObj);
                sessionMgr = mgrObj as IAudioSessionManager2;
                if (sessionMgr == null) return;

                sessionMgr.GetSessionEnumerator(out sessionEnum);
                if (sessionEnum == null) return;

                sessionEnum.GetCount(out int count);
                for (int i = 0; i < count; i++)
                {
                    sessionEnum.GetSession(i, out IAudioSessionControl ctrl);
                    if (ctrl is IAudioSessionControl2 ctrl2)
                    {
                        ctrl2.GetProcessId(out uint pid);
                        if (pid > 0)
                        {
                            try
                            {
                                using var proc = Process.GetProcessById((int)pid);
                                if (proc.ProcessName.Contains("Spotify", StringComparison.OrdinalIgnoreCase))
                                {
                                    _spotifySessionMeter = ctrl as IAudioMeterInformation;
                                    _spotifySessionVolume = ctrl as ISimpleAudioVolume;
                                    break;
                                }
                            }
                            catch { }
                        }
                    }
                    if (ctrl != null) Marshal.ReleaseComObject(ctrl);
                }
            }
            catch { }
            finally
            {
                if (sessionEnum != null) Marshal.ReleaseComObject(sessionEnum);
                if (sessionMgr != null) Marshal.ReleaseComObject(sessionMgr);
            }
        }

        private void ReleaseComObjects()
        {
            if (_spotifySessionMeter != null) { Marshal.ReleaseComObject(_spotifySessionMeter); _spotifySessionMeter = null; }
            if (_spotifySessionVolume != null) { Marshal.ReleaseComObject(_spotifySessionVolume); _spotifySessionVolume = null; }
            if (_masterMeter != null) { Marshal.ReleaseComObject(_masterMeter); _masterMeter = null; }
            if (_endpointVolume != null) { Marshal.ReleaseComObject(_endpointVolume); _endpointVolume = null; }
            if (_defaultDevice != null) { Marshal.ReleaseComObject(_defaultDevice); _defaultDevice = null; }
            if (_enumerator != null) { Marshal.ReleaseComObject(_enumerator); _enumerator = null; }
        }

        public void Dispose()
        {
            ReleaseComObjects();
        }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IntPtr ppDevices);
            int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        }

        [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioMeterInformation
        {
            int GetPeakValue(out float pfPeak);
        }

        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioEndpointVolume
        {
            int RegisterControlChangeNotify(IntPtr pNotify);
            int UnregisterControlChangeNotify(IntPtr pNotify);
            int GetChannelCount(out uint pnChannelCount);
            int SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);
            int SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);
            int GetMasterVolumeLevel(out float pfLevelDB);
            int GetMasterVolumeLevelScalar(out float pfLevel);
            int SetChannelVolumeLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);
            int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, ref Guid pguidEventContext);
            int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
            int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
            int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);
            int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
        }

        [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionManager2
        {
            int GetAudioSessionControl(IntPtr AudioSessionGuid, uint StreamFlags, out IntPtr SessionControl);
            int GetSimpleAudioVolume(IntPtr AudioSessionGuid, uint StreamFlags, out IntPtr AudioVolume);
            int GetSessionEnumerator(out IAudioSessionEnumerator SessionEnum);
        }

        [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionEnumerator
        {
            int GetCount(out int SessionCount);
            int GetSession(int SessionCount, out IAudioSessionControl Session);
        }

        [ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionControl
        {
            int GetState(out int pRetVal);
        }

        [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionControl2
        {
            int GetState(out int pRetVal);
            int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
            int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
            int GetGroupingParam(out Guid pRetVal);
            int SetGroupingParam(ref Guid Override, ref Guid EventContext);
            int RegisterAudioSessionNotification(IntPtr NewNotifications);
            int UnregisterAudioSessionNotification(IntPtr NewNotifications);
            int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            int GetProcessId(out uint pRetVal);
        }

        [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISimpleAudioVolume
        {
            int SetMasterVolume(float fLevel, ref Guid EventContext);
            int GetMasterVolume(out float pfLevel);
            int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid EventContext);
            int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
        }
    }
}