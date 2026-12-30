# Spotify Lyrics Overlay v1.0.3

## English

What's new compared to **v1.0.2**:

### New Features
- **Real-Time Liquid Glass Refraction (`LiquidGlassRefraction.cs`)**: Added true water-drop SDF quarter-circle bevel refraction with subtle edge-only RGB chromatic dispersion using Windows `WDA_EXCLUDEFROMCAPTURE` + `BitBlt`, plus a 4-layer optical specular/caustic/bevel stack.
- **Liquid Glass Controls & Semi-Transparent Settings UI**: Applied live Liquid Glass refraction and semi-transparent frosted inner section cards to `SettingsWindow`, and added **Glass Thickness**, **Edge Distortion**, and **Chromatic Dispersion** sliders.
- **Display Refresh Rate Sync**: Enabled **Follow Display Refresh Rate** by default (Win32 `EnumDisplaySettings`), syncing lyric rendering, morph animation, and refraction timers; added a manual **30–240 Hz** slider + auto-correcting numeric input box.
- **GPU Rendering Preference**: Added **Auto / iGPU / dGPU** selection via Windows DirectX `UserGpuPreferences` (lists detected GPU names; takes effect on restart).
- **Auto Top-Center on First Launch**: When `config.json` is empty or has an invalid position, automatically centers the overlay at the top center of the active monitor work area for any screen resolution.
- **Real-Time Morph Refraction Toggle**: Added an optional **High Perf Real-Time Morph Refraction** toggle (default OFF for low CPU and artifact-free resizing).

### Improvements & Fixes
- **Smooth `EaseOutCubic` Window Morphing**: Pre-calculates final target dimensions and plays a single time-based 240 ms `EaseOutCubic` animation instead of stuttering mid-resize; fixed stretched refraction distortion and abrupt opacity flashes during resizing with smooth blur-linked fade transitions.
- **Dynamic Transition Blur**: Scaled refraction softness and morph transition opacity directly with the Liquid Glass blur slider (`EdgeBlurRadius`).
- **Strict Title / Artist / Duration Matching**: Added artist mismatch penalty (`-30`), Live/DJ/Cover/Remix variant keyword penalty (`-25`), tighter title substring ratio (`≥ 0.55`), stricter duration scoring, and bumped cache key prefix (`v2|`) to fix mismatched tracks (e.g., cover/wrong-version lyrics).
- **Settings Toggle Fixes**: Fixed saving/applying when toggling **Real-Time Morph Refraction** or **Follow Display Refresh Rate** directly.

### Requirements
- Windows 10 / 11 (x64)
- [.NET 8.0 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/8.0)

---

## 繁體中文

相較於 **v1.0.2** 的更新內容：

### 新增功能
- **即時液態玻璃水滴折射（`LiquidGlassRefraction.cs`）**：採用 Windows `WDA_EXCLUDEFROMCAPTURE` + `BitBlt` 與預計算圓角矩形 **SDF 四分之一圓弧透鏡 LUT**，實現真實邊緣折彎扭曲、微弱 RGB 色散與 4 層光學高光／焦散疊層。
- **玻璃微調滑桿與半透明設定 UI**：設定視窗同步套用即時液態玻璃折射，內層區域卡片與輸入框全面改為半透明毛玻璃；新增 **玻璃厚度**、**邊緣扭曲強度** 與 **色散強度** 滑桿。
- **跟隨即時螢幕刷新率**：預設自動偵測螢幕 Hz（Win32 `EnumDisplaySettings`）並統一同步渲染／形變／折射計時器；關閉後可用 **`30–240 Hz` 滑桿與輸入框**（自動校正不合法輸入）。
- **指定 GPU 渲染**：預設 **自動**，筆電用戶可選 **內顯（省電）** 或 **獨顯（高效能）**（透過 Windows `UserGpuPreferences`，顯示偵測顯卡名稱，重啟後生效）。
- **首次開啟自動置中**：設定檔為空或座標無效時，依目前螢幕工作區解析度自動置於頂部中央。
- **高效能即時形變折射開關**：預設關閉（省效能且不拉扯變形），開啟後形變期間仍逐幀即時運算折射。

### 優化與修正
- **滑順 `EaseOutCubic` 形變動畫**：改為先算好目標尺寸再播放單次 240 ms 時間曲線動畫，並修正一般模式形變期間的拉扯變形與突兀閃透明問題。
- **過渡模糊度連動**：將折射柔化程度與形變過渡透明度改為連動 **液態玻璃模糊度**（`EdgeBlurRadius`）。
- **強化歌名、歌手與長度校驗**：加入歌手明確不符扣分（`-30`）、Live／DJ／翻唱／伴奏等版本關鍵字扣分（`-25`）、更嚴格的標題比例與時長校驗，並升級快取版本（`v2|`）以自動重抓正確歌詞。
- **修復開關套用**：修正單獨切換「高效能即時形變折射」與「跟隨即時螢幕刷新率」開關未儲存生效的問題。

### 系統需求
- Windows 10 / 11（x64）
- [.NET 8.0 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/8.0)
