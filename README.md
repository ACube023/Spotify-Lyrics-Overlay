# Spotify Lyrics Overlay

A lightweight Windows desktop lyrics overlay for Spotify featuring a C++ SMTC backend and a C# WPF frontend with **real-time Liquid Glass refraction** / **Acrylic** materials and automatic multi-source synced & word-by-word lyrics.

![Spotify Lyrics Overlay — Real-Time Liquid Glass Preview](docs/images/liquid-glass-preview.jpg)

---

## Features

- **Real-Time Track Sync**: Reads currently playing track metadata, playback state, position, and duration from Windows System Media Transport Controls (`SmtcReader.exe`).
- **Real-Time Liquid Glass (Water-Drop SDF Refraction)**:
  - Uses Windows `WDA_EXCLUDEFROMCAPTURE` + `BitBlt` with a precomputed rounded-rectangle **SDF quarter-circle bevel lens LUT** for curved edge refraction and subtle RGB chromatic dispersion without capturing itself.
  - Multi-layer optical stack: top meniscus dome sheen, diagonal caustic edge, bottom bounce glow, inner thickness bevel, and Fresnel rim.
  - Dynamic blur softness linked to the blur slider (`0–24 px`), plus customizable **Glass Thickness**, **Edge Distortion**, **Chromatic Dispersion**, and **Refraction Highlight**.
  - **Smooth Morphing**: Pre-calculated target size with frame-rate-independent `EaseOutCubic` (240 ms) resizing, smooth refraction fade transition (default low-CPU mode), and an optional **Real-Time Morph Refraction (High Perf)** toggle.
  - Also applied to the **Settings UI** with semi-transparent frosted inner section cards.
- **Multi-Source Synced, Word-by-Word & Unsynced Lyrics**:
  - Supports 6 lyric sources (**QQ Music**, **NetEase Cloud Music**, **Kugou**, **Qishui** local API, **LRCLIB**, and **Musixmatch**) with parallel health probing, P50 latency ranking, circuit-breaker fallback, and unified LRCLIB-compatible cleaning.
  - Strict **title / artist / variant-keyword / duration** verification (penalizes wrong artists, Live/DJ/Cover/Remix mismatches, and large duration differences) to prevent wrong-track matches.
  - Prioritizes **word-synced > line-synced > plain text** (including LRCLIB word-synced lyrics when available).
  - Supports **Word-by-Word Lyrics** (`Gradient` smooth per-word adaptive speed sweep), **Breathing**, and **Highlight** progress effects.
  - Smooth vertical auto-scroll (all-white text, no transition fade) for unsynced plain lyrics.
- **Zero-Config Automation & Repair**:
  - Automatically provisions/renews anonymous cookies for NetEase and handles QQ 403 fallback.
  - Drag-and-drop source ordering module list in Settings with a single glowing insertion indicator and per-source enable/disable toggle.
  - Built-in environment check & one-click repair dialog (`DependencyDialog`) for local `qishui-api` setup and runtime checks, plus an optional silent startup self-check toggle (default OFF).
- **Display, Refresh Rate & GPU Controls**:
  - **Dynamic Island** or **Plain Lyrics** floating mode with **Single**, **Two**, and **Multi** (1–9 lines) layouts and real-time adaptive width.
  - Auto-centers at the **top center of the active work area** on first launch (empty config) regardless of monitor resolution.
  - **Follow Display Refresh Rate** enabled by default (via Win32 `EnumDisplaySettings`), with a manual **30–240 Hz** slider + auto-correcting numeric input.
  - **GPU Rendering Preference** (`Auto` / `iGPU` / `dGPU`) via Windows DirectX `UserGpuPreferences` (shows detected GPU names; takes effect on restart).
  - Optional **Traditional / Simplified Chinese** auto-conversion (default OFF) with instant live preview.
- **Interaction & Controls**:
  - Click-through lock toggle with global hotkey (`Ctrl + Alt + L`).
  - Lyric timing offset fine-tuning with `Ctrl + Alt + Left / Right` (±10 ms, auto-remembered per source).
  - Hover toolbar (when unlocked) for quick mode switching, lock, settings, and hide-to-tray.
  - `Ctrl + Mouse Wheel` to adjust font size directly.
  - Built-in **English** (default) and **Traditional Chinese (`中文`)** UI.

---

## Usage

1. Run `Release\SpotifyLyricsIsland.exe` (requires Windows 10/11 and .NET 8.0 Desktop Runtime x64).
2. Play a song in Spotify; lyrics load and sync automatically.
3. Hover over the overlay (when unlocked) or double-click the system tray icon (`Spotify Lyrics Overlay`) to open Settings.
4. Drag the overlay to reposition it; press `Ctrl + Alt + L` to lock/unlock mouse click-through.

---

## Build Steps

### Prerequisites
- Windows 10 / 11 (x64)
- Visual Studio 2022 / Build Tools with **Desktop development with C++**
- **.NET 8.0 SDK (x64)**

### Build
Double-click `build.bat` or run it from a terminal in the repository root:

```bat
build.bat
```

Build outputs are generated in `Release\`:
- `SmtcReader.exe` (C++ SMTC backend)
- `SpotifyLyricsIsland.exe` (C# WPF frontend)
- `config.json` (default settings, generated on first launch)

---

# Spotify Lyrics Overlay（中文）

一款輕量的 Windows Spotify 桌面歌詞懸浮工具，採用 C++ SMTC 後端與 C# WPF 前端，支援 **即時液態玻璃水滴折射（Liquid Glass）**／**壓克力（Acrylic）** 材質與多來源自動同步、逐字歌詞顯示。

![Spotify Lyrics Overlay — 即時液態玻璃效果展示](docs/images/liquid-glass-preview.jpg)

---

## 功能說明

- **即時播放資訊同步**：透過 Windows System Media Transport Controls（`SmtcReader.exe`）讀取目前播放曲目、狀態、進度與總時長。
- **即時液態玻璃（水滴 SDF 折射效果）**：
  - 採用 Windows `WDA_EXCLUDEFROMCAPTURE` + `BitBlt` 與預計算圓角矩形 **SDF 四分之一圓弧透鏡 LUT**，在膠囊邊緣呈現真實水滴彎折與微弱 RGB 色散，不拍到自身視窗。
  - 4 層光學疊層：頂部穹頂高光、對角微色散反光、底部焦散回光、內凹厚玻璃暗邊與菲涅爾高光外框。
  - 過渡模糊度直接連動模糊滑桿（`0–24 px`），並可自訂 **玻璃厚度**、**邊緣扭曲強度**、**色散強度** 與 **折射高光強度**。
  - **滑順形變動畫**：先計算目標尺寸再以 `EaseOutCubic`（240 ms）一次到位，一般模式於形變期間平滑過渡不突兀閃透明且省效能；另提供「**高效能即時形變折射**」開關供高階配備選用。
  - **設定視窗同步套用**：內層區域塊與控制項改為半透明毛玻璃質感，折射背景自然穿透。
- **多來源實時、逐字與純文字歌詞**：
  - 支援 6 大歌詞來源（**QQ 音樂**、**網易雲音樂**、**酷狗音樂**、**汽水音樂**本機服務、**LRCLIB**、**Musixmatch**），內建啟動健康探測、延遲排序、失敗熔斷重排與統一 LRCLIB 相容格式清洗。
  - 強化 **歌名／歌手／版本關鍵字／歌曲長度** 嚴格校驗（歌手不符與 Live／DJ／翻唱／伴奏等差異扣分），降低誤配同名翻唱或不同版本歌詞的機率。
  - 依 **逐字同步 > 行同步 > 純文字** 優先顯示（LRCLIB 具備逐字同步時亦會優先顯示）。
  - 支援 **啟用逐字歌詞**（**漸層**隨每字即時調整平滑速度）、**呼吸燈**、**高亮** 三種當前句效果；純文字歌詞支援平滑垂直自動滾動。
- **全自動零設定與自我修復**：
  - 自動申請並續期網易雲匿名憑證，QQ 音樂遇 403 自動補齊臨時 Cookie，無需手動輸入。
  - 設定頁支援**模組上下拖曳排序**（兩模組間顯示單一發光提示條）與點擊圖示停用／啟用來源。
  - 內建環境檢查與**一鍵修復視窗**（可協助安裝與修復本機 `qishui-api` 服務），並提供「啟動靜默自檢」開關（預設關閉）。
- **顯示、刷新率與 GPU 控制**：
  - 可切換 **靈動島** 與 **純歌詞** 懸浮顯示，支援 **單行**、**雙行**、**多行（1–9 行）** 版面與寬度自適應。
  - **首次開啟自動置中**：設定檔為空或座標異常時，自動依目前螢幕工作區域解析度置於頂部中央。
  - 預設 **跟隨即時螢幕刷新率**（透過 Win32 `EnumDisplaySettings` 偵測），關閉後可使用 **`30–240 Hz` 滑桿與輸入框**（自動校正不合法輸入）。
  - **指定 GPU 渲染**（預設 **自動**，筆電用戶可選 **內顯／獨顯**，自動顯示偵測到的顯卡名稱，重啟後生效）。
  - 內建 **繁體 / 简体** 自動轉換（預設關閉），切換後即時套用至目前歌詞。
- **操作與互動**：
  - 全域快捷鍵 `Ctrl + Alt + L` 切換滑鼠穿透鎖定。
  - `Ctrl + Alt + ← / →` 微調歌詞時間軸偏移（±10 ms，依來源自動記憶）。
  - 未鎖定時懸停右側可快速切換模式、鎖定、開啟設定與縮小至系統匣；`Ctrl + 滾輪` 可即時調整字體大小。
  - 內建 **EN（預設）** 與 **中文** 介面，可於設定視窗最底部即時切換。

---

## 使用步驟

1. 執行 `Release\SpotifyLyricsIsland.exe`（需 Windows 10/11 與 .NET 8.0 Desktop Runtime x64）。
2. 在 Spotify 播放歌曲，程式將自動同步並顯示歌詞。
3. 未鎖定狀態下將滑鼠移至歌詞右側工具列，或雙擊系統匣圖示 `Spotify Lyrics Overlay` 開啟設定視窗。
4. 拖曳歌詞視窗可調整位置；按 `Ctrl + Alt + L` 可鎖定或解鎖滑鼠穿透。

---

## 建置步驟

### 環境需求
- Windows 10 / 11（x64）
- Visual Studio 2022 / Build Tools（需包含 **C++ 桌面開發** 工作負載）
- **.NET 8.0 SDK（x64）**

### 編譯指令
在專案根目錄雙擊執行 `build.bat`，或在終端機執行：

```bat
build.bat
```

編譯產物會輸出至 `Release\` 資料夾：
- `SmtcReader.exe`（C++ SMTC 後端）
- `SpotifyLyricsIsland.exe`（C# WPF 前端）
- `config.json`（預設設定檔，首次執行自動產生）
