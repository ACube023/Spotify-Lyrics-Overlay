using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SpotifyLyricsIsland
{
    /// <summary>
    /// 即時水滴透鏡折射引擎（模擬 Apple Liquid Glass / iOS 26 物理邊緣折射 + 色散）。
    /// 使用 WDA_EXCLUDEFROMCAPTURE 排除自身視窗，透過 BitBlt 擷取背後畫面，
    /// 以預計算的圓角矩形 SDF 四分之一圓弧透鏡 LUT 做邊緣折射扭曲與 RGB 色散。
    /// 內建像素簽章快取（靜止時跳過重算）與降採樣選項（大視窗如設定頁也能流暢運行）。
    /// </summary>
    internal sealed class LiquidGlassRefraction : IDisposable
    {
        private const uint WDA_NONE = 0x00000000;
        private const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;
        private const int SRCCOPY = 0x00CC0020;

        [DllImport("user32.dll")]
        private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateDIBSection(
            IntPtr hdc, ref BITMAPINFO pbmi, uint iUsage,
            out IntPtr ppvBits, IntPtr hSection, uint dwOffset);

        [DllImport("gdi32.dll")]
        private static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        [DllImport("gdi32.dll")]
        private static extern bool BitBlt(
            IntPtr hdcDest, int xDest, int yDest, int w, int h,
            IntPtr hdcSrc, int xSrc, int ySrc, int rop);

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public int biSize;
            public int biWidth;
            public int biHeight;
            public short biPlanes;
            public short biBitCount;
            public int biCompression;
            public int biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public int biClrUsed;
            public int biClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFO
        {
            public BITMAPINFOHEADER bmiHeader;
            public uint bmiColors;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        private const int Pad = 18;

        private IntPtr _configuredHwnd = IntPtr.Zero;
        private bool _affinityEnabled;

        private int _capW;
        private int _capH;
        private IntPtr _memDc = IntPtr.Zero;
        private IntPtr _dibBmp = IntPtr.Zero;
        private IntPtr _oldBmp = IntPtr.Zero;
        private IntPtr _dibBits = IntPtr.Zero;

        private byte[] _srcBuf = Array.Empty<byte>();
        private byte[] _blurBuf = Array.Empty<byte>();
        private byte[] _dstBuf = Array.Empty<byte>();

        // 靜止畫面快速跳過簽章
        private int _lastRectL;
        private int _lastRectT;
        private int _lastRectW;
        private int _lastRectH;
        private ulong _lastPixelHash;
        private bool _hasValidFrame;

        // LUT 快取（尺寸 / 圓角 / 強度 / 厚度 / 扭曲 / 色散 變更時才重算）
        private int _lutW;
        private int _lutH;
        private float _lutRadius = -1f;
        private float _lutHighlight = -1f;
        private float _lutThickness = -1f;
        private float _lutDistortion = -1f;
        private float _lutDispersion = -1f;
        private float _lastBlur01 = -1f;
        private float[] _sampleX = Array.Empty<float>();
        private float[] _sampleY = Array.Empty<float>();
        private float[] _dispX = Array.Empty<float>();
        private float[] _dispY = Array.Empty<float>();
        private byte[] _alphaMask = Array.Empty<byte>();
        private float[] _rimHighlight = Array.Empty<float>();

        private WriteableBitmap? _output;
        private int _outW;
        private int _outH;

        public WriteableBitmap? Output => _output;

        public void Invalidate()
        {
            _hasValidFrame = false;
        }

        public void SetEnabled(Window window, bool enabled)
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            if (hwnd != _configuredHwnd || _affinityEnabled != enabled)
            {
                _configuredHwnd = hwnd;
                _affinityEnabled = enabled;
                _hasValidFrame = false;
                try
                {
                    SetWindowDisplayAffinity(hwnd, enabled ? WDA_EXCLUDEFROMCAPTURE : WDA_NONE);
                }
                catch { }
            }
        }

        public bool Update(
            Window window,
            double cornerRadiusDip,
            double highlight01,
            double thickness01 = 0.55,
            double distortion01 = 0.60,
            double dispersion01 = 0.45,
            double blur01 = 0.58,
            double insetDip = 0.0,
            bool darkTint = true,
            bool forceRefresh = false)
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return false;

            if (!_affinityEnabled) SetEnabled(window, true);
            if (!GetWindowRect(hwnd, out RECT rect)) return false;

            var dpi = VisualTreeHelper.GetDpi(window);
            int insetPx = (int)Math.Round(Math.Max(0.0, insetDip) * dpi.DpiScaleX);
            int targetL = rect.Left + insetPx;
            int targetT = rect.Top + insetPx;
            int w = (rect.Right - rect.Left) - insetPx * 2;
            int h = (rect.Bottom - rect.Top) - insetPx * 2;
            if (w < 8 || h < 8 || w > 2600 || h > 1600) return false;

            // 大面積視窗（如設定頁）自動 2x 降採樣，維持 GPU/CPU 超低延遲
            int step = (w * h > 120_000) ? 2 : 1;
            int outW = Math.Max(4, w / step);
            int outH = Math.Max(4, h / step);

            float radiusPx = (float)Math.Clamp((cornerRadiusDip * dpi.DpiScaleX) / step, 2.0, Math.Min(outW, outH) * 0.5);
            float hi = (float)Math.Clamp(highlight01, 0.0, 1.0);
            float thick = (float)Math.Clamp(thickness01, 0.0, 1.0);
            float dist = (float)Math.Clamp(distortion01, 0.0, 1.0);
            float disp = (float)Math.Clamp(dispersion01, 0.0, 1.0);
            float blur = (float)Math.Clamp(blur01, 0.0, 1.0);

            int padScaled = Pad;
            int capW = w + padScaled * 2;
            int capH = h + padScaled * 2;
            EnsureCaptureBuffer(capW, capH);

            bool lutDirty = EnsureLut(outW, outH, step, padScaled, radiusPx, hi, thick, dist, disp);
            EnsureOutput(outW, outH);

            IntPtr screenDc = GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero) return false;
            try
            {
                if (!BitBlt(_memDc, 0, 0, capW, capH, screenDc, targetL - padScaled, targetT - padScaled, SRCCOPY))
                    return false;
            }
            finally
            {
                ReleaseDC(IntPtr.Zero, screenDc);
            }

            int capBytes = capW * capH * 4;
            if (_srcBuf.Length < capBytes) _srcBuf = new byte[capBytes];
            Marshal.Copy(_dibBits, _srcBuf, 0, capBytes);

            // 快速取樣雜湊：位置、參數與背景都未改變時直接跳過模糊與折射運算
            bool blurChanged = Math.Abs(_lastBlur01 - blur) >= 0.03f;
            ulong hash = ComputeSampleHash(_srcBuf, capW, capH);
            if (!forceRefresh && !lutDirty && !blurChanged && _hasValidFrame &&
                _lastRectL == targetL && _lastRectT == targetT &&
                _lastRectW == w && _lastRectH == h &&
                _lastPixelHash == hash)
            {
                return false;
            }

            _lastRectL = targetL;
            _lastRectT = targetT;
            _lastRectW = w;
            _lastRectH = h;
            _lastPixelHash = hash;
            _lastBlur01 = blur;
            _hasValidFrame = true;

            if (_blurBuf.Length < capBytes) _blurBuf = new byte[capBytes];
            if (blur <= 0.02f)
            {
                Buffer.BlockCopy(_srcBuf, 0, _blurBuf, 0, capBytes);
            }
            else
            {
                int tap = Math.Clamp((int)Math.Round(1f + blur * (step == 2 ? 4.5f : 3.5f)), 1, 6);
                FastSoftBlur(_srcBuf, _blurBuf, capW, capH, tap);
                if (blur >= 0.62f)
                {
                    // 高模糊度時追加一次輕量回混，讓過渡更柔和絲滑
                    FastSoftBlur(_blurBuf, _srcBuf, capW, capH, Math.Max(1, tap - 1));
                    Buffer.BlockCopy(_srcBuf, 0, _blurBuf, 0, capBytes);
                }
            }

            int dstBytes = outW * outH * 4;
            if (_dstBuf.Length < dstBytes) _dstBuf = new byte[dstBytes];

            float maxX = capW - 1.001f;
            float maxY = capH - 1.001f;
            float tintMul = darkTint ? 0.90f : 1.02f;

            int pixelCount = outW * outH;
            for (int i = 0; i < pixelCount; i++)
            {
                byte a = _alphaMask[i];
                int di = i * 4;
                if (a == 0)
                {
                    _dstBuf[di] = 0;
                    _dstBuf[di + 1] = 0;
                    _dstBuf[di + 2] = 0;
                    _dstBuf[di + 3] = 0;
                    continue;
                }

                float sx = _sampleX[i];
                float sy = _sampleY[i];
                float dx = _dispX[i];
                float dy = _dispY[i];

                SampleBilinear(_blurBuf, capW, sx, sy, maxX, maxY, out float r, out float g, out float b);
                if (dx != 0f || dy != 0f)
                {
                    SampleBilinear(_blurBuf, capW, sx - dx, sy - dy, maxX, maxY, out r, out _, out _);
                    SampleBilinear(_blurBuf, capW, sx + dx, sy + dy, maxX, maxY, out _, out _, out b);
                }

                float spec = _rimHighlight[i];
                float af = a / 255f;

                _dstBuf[di] = (byte)(Math.Clamp(b * tintMul + spec * 245f, 0f, 255f) * af);
                _dstBuf[di + 1] = (byte)(Math.Clamp(g * tintMul + spec * 248f, 0f, 255f) * af);
                _dstBuf[di + 2] = (byte)(Math.Clamp(r * tintMul + spec * 255f, 0f, 255f) * af);
                _dstBuf[di + 3] = a;
            }

            _output!.WritePixels(new Int32Rect(0, 0, outW, outH), _dstBuf, outW * 4, 0);
            return true;
        }

        private static ulong ComputeSampleHash(byte[] buf, int w, int h)
        {
            ulong hash = 14695981039346656037UL;
            int stepY = Math.Max(1, h / 6);
            int stepX = Math.Max(1, w / 8);
            int stride = w * 4;
            for (int y = stepY / 2; y < h; y += stepY)
            {
                int row = y * stride;
                for (int x = stepX / 2; x < w; x += stepX)
                {
                    int i = row + x * 4;
                    hash ^= (uint)(buf[i] | (buf[i + 1] << 8) | (buf[i + 2] << 16));
                    hash *= 1099511628211UL;
                }
            }
            return hash;
        }

        private static void SampleBilinear(
            byte[] buf, int strideW, float x, float y, float maxX, float maxY,
            out float r, out float g, out float b)
        {
            if (x < 0f) x = 0f; else if (x > maxX) x = maxX;
            if (y < 0f) y = 0f; else if (y > maxY) y = maxY;

            int x0 = (int)x;
            int y0 = (int)y;
            float fx = x - x0;
            float fy = y - y0;
            float ifx = 1f - fx;
            float ify = 1f - fy;

            int row0 = y0 * strideW * 4;
            int row1 = row0 + strideW * 4;
            int c00 = row0 + x0 * 4;
            int c10 = c00 + 4;
            int c01 = row1 + x0 * 4;
            int c11 = c01 + 4;

            float w00 = ifx * ify;
            float w10 = fx * ify;
            float w01 = ifx * fy;
            float w11 = fx * fy;

            b = buf[c00] * w00 + buf[c10] * w10 + buf[c01] * w01 + buf[c11] * w11;
            g = buf[c00 + 1] * w00 + buf[c10 + 1] * w10 + buf[c01 + 1] * w01 + buf[c11 + 1] * w11;
            r = buf[c00 + 2] * w00 + buf[c10 + 2] * w10 + buf[c01 + 2] * w01 + buf[c11 + 2] * w11;
        }

        private static void FastSoftBlur(byte[] src, byte[] dst, int w, int h, int tap)
        {
            int stride = w * 4;
            for (int y = 0; y < h; y++)
            {
                int row = y * stride;
                int yUp = Math.Max(0, y - tap) * stride;
                int yDn = Math.Min(h - 1, y + tap) * stride;

                for (int x = 0; x < w; x++)
                {
                    int xL = Math.Max(0, x - tap) * 4;
                    int xR = Math.Min(w - 1, x + tap) * 4;
                    int xc = x * 4;

                    int iC = row + xc;
                    int iL = row + xL;
                    int iR = row + xR;
                    int iU = yUp + xc;
                    int iD = yDn + xc;

                    dst[iC] = (byte)((src[iC] * 2 + src[iL] + src[iR] + src[iU] + src[iD]) / 6);
                    dst[iC + 1] = (byte)((src[iC + 1] * 2 + src[iL + 1] + src[iR + 1] + src[iU + 1] + src[iD + 1]) / 6);
                    dst[iC + 2] = (byte)((src[iC + 2] * 2 + src[iL + 2] + src[iR + 2] + src[iU + 2] + src[iD + 2]) / 6);
                    dst[iC + 3] = 255;
                }
            }
        }

        private bool EnsureLut(
            int w, int h, int step, int padScaled, float radiusPx,
            float hi, float thick, float dist, float disp)
        {
            if (_lutW == w && _lutH == h &&
                Math.Abs(_lutRadius - radiusPx) < 0.5f &&
                Math.Abs(_lutHighlight - hi) < 0.015f &&
                Math.Abs(_lutThickness - thick) < 0.015f &&
                Math.Abs(_lutDistortion - dist) < 0.015f &&
                Math.Abs(_lutDispersion - disp) < 0.015f)
            {
                return false;
            }

            _lutW = w;
            _lutH = h;
            _lutRadius = radiusPx;
            _lutHighlight = hi;
            _lutThickness = thick;
            _lutDistortion = dist;
            _lutDispersion = disp;

            int count = w * h;
            _sampleX = new float[count];
            _sampleY = new float[count];
            _dispX = new float[count];
            _dispY = new float[count];
            _alphaMask = new byte[count];
            _rimHighlight = new float[count];

            float halfW = w * 0.5f;
            float halfH = h * 0.5f;
            float boxW = halfW - radiusPx;
            float boxH = halfH - radiusPx;

            // 厚度決定邊緣曲面帶寬度；扭曲與色散各自獨立調整
            float maxBevel = Math.Clamp(Math.Min(w, h) * 0.45f, 8f, 44f);
            float bevelW = Math.Clamp(6f + thick * maxBevel, 6f, maxBevel);
            float refractAmp = dist * (14.5f + thick * 9.0f);
            float dispersionAmp = disp * (2.6f + thick * 1.4f);

            const float lightX = -0.58f;
            const float lightY = -0.81f;

            for (int y = 0; y < h; y++)
            {
                float py = y + 0.5f - halfH;
                float qy = Math.Abs(py) - boxH;
                float sySign = py >= 0f ? 1f : -1f;

                for (int x = 0; x < w; x++)
                {
                    int idx = y * w + x;
                    float px = x + 0.5f - halfW;
                    float qx = Math.Abs(px) - boxW;
                    float sxSign = px >= 0f ? 1f : -1f;

                    float maxQx = Math.Max(qx, 0f);
                    float maxQy = Math.Max(qy, 0f);
                    float outDist = MathF.Sqrt(maxQx * maxQx + maxQy * maxQy);
                    float inDist = Math.Min(Math.Max(qx, qy), 0f);
                    float sdf = outDist + inDist - radiusPx;

                    if (sdf > 0.75f)
                    {
                        _alphaMask[idx] = 0;
                        continue;
                    }

                    float aa = sdf < -0.75f ? 1f : Math.Clamp((0.75f - sdf) / 1.5f, 0f, 1f);
                    _alphaMask[idx] = (byte)Math.Round(aa * 255f);

                    float nx, ny;
                    if (outDist > 0.0001f)
                    {
                        nx = (maxQx / outDist) * sxSign;
                        ny = (maxQy / outDist) * sySign;
                    }
                    else if (qx > qy)
                    {
                        nx = sxSign;
                        ny = 0f;
                    }
                    else
                    {
                        nx = 0f;
                        ny = sySign;
                    }

                    float t = 1f - Math.Clamp(-sdf / bevelW, 0f, 1f);
                    float lensCurve = t > 0f ? (1f - MathF.Sqrt(Math.Max(0f, 1f - t * t))) : 0f;

                    // 映射回原解析度擷取區座標
                    float baseX = padScaled + x * step - px * step * (0.015f + 0.018f * thick);
                    float baseY = padScaled + y * step - py * step * (0.015f + 0.018f * thick);

                    float shift = lensCurve * refractAmp;
                    _sampleX[idx] = baseX - nx * shift;
                    _sampleY[idx] = baseY - ny * shift;

                    if (t > 0.22f && dispersionAmp > 0.01f)
                    {
                        float dFactor = (t - 0.22f) / 0.78f;
                        dFactor = dFactor * dFactor * dispersionAmp;
                        _dispX[idx] = nx * dFactor;
                        _dispY[idx] = ny * dFactor;
                    }
                    else
                    {
                        _dispX[idx] = 0f;
                        _dispY[idx] = 0f;
                    }

                    float ndotl = Math.Max(0f, nx * lightX + ny * lightY);
                    _rimHighlight[idx] = t * t * (0.045f + 0.14f * ndotl) * (0.4f + 0.6f * hi);
                }
            }
            return true;
        }

        private void EnsureOutput(int w, int h)
        {
            if (_output != null && _outW == w && _outH == h) return;
            _outW = w;
            _outH = h;
            _output = new WriteableBitmap(w, h, 96, 96, PixelFormats.Pbgra32, null);
        }

        private void EnsureCaptureBuffer(int w, int h)
        {
            if (_memDc != IntPtr.Zero && _capW == w && _capH == h) return;
            ReleaseCaptureBuffer();

            IntPtr screenDc = GetDC(IntPtr.Zero);
            _memDc = CreateCompatibleDC(screenDc);
            ReleaseDC(IntPtr.Zero, screenDc);

            var bmi = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = w,
                    biHeight = -h,
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0
                }
            };

            _dibBmp = CreateDIBSection(_memDc, ref bmi, 0, out _dibBits, IntPtr.Zero, 0);
            _oldBmp = SelectObject(_memDc, _dibBmp);
            _capW = w;
            _capH = h;
        }

        private void ReleaseCaptureBuffer()
        {
            if (_memDc != IntPtr.Zero && _oldBmp != IntPtr.Zero)
            {
                SelectObject(_memDc, _oldBmp);
                _oldBmp = IntPtr.Zero;
            }
            if (_dibBmp != IntPtr.Zero)
            {
                DeleteObject(_dibBmp);
                _dibBmp = IntPtr.Zero;
            }
            if (_memDc != IntPtr.Zero)
            {
                DeleteDC(_memDc);
                _memDc = IntPtr.Zero;
            }
            _dibBits = IntPtr.Zero;
            _capW = 0;
            _capH = 0;
        }

        public void Dispose()
        {
            if (_configuredHwnd != IntPtr.Zero && _affinityEnabled)
            {
                try { SetWindowDisplayAffinity(_configuredHwnd, WDA_NONE); } catch { }
                _affinityEnabled = false;
            }
            ReleaseCaptureBuffer();
        }
    }
}
