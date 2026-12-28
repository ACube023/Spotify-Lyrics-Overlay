# Spotify Lyrics Overlay v1.0.0

A lightweight Windows desktop lyrics overlay for Spotify featuring a C++ SMTC backend and a C# WPF frontend with **Liquid Glass** / **Acrylic** materials and real-time synced lyrics via LRCLIB.

---

## Features

- **Real-Time Track Sync**: Reads currently playing track metadata, playback state, position, and duration from Windows System Media Transport Controls (`SmtcReader.exe`).
- **Synced & Unsynced Lyrics (LRCLIB、Musixmatch)**:
  - Automatically fetches and caches lyrics from LRCLIB、Musixmatch.
  - Supports **Gradient** (karaoke sweep), **Breathing**, and **Highlight** progress effects for synced lyrics.
  - Smooth vertical auto-scroll (all-white text, no transition fade) for unsynced plain lyrics, with configurable scroll duration (defaults to track length).
- **Display Modes**:
  - **Dynamic Island** or **Plain Lyrics** floating mode.
  - **Single**, **Two**, and **Multi** (1–9 lines) layouts with real-time adaptive width (applies to both Island and Plain modes) and smooth marquee scrolling for long lines.
- **Materials & Visuals**:
  - **Liquid Glass** (default) with adjustable refraction highlight intensity, or **Acrylic**.
  - Customizable transparency, edge glow rim intensity, font sizes, and timing offset.
  - Center-expanding audio-reactive visualizer bars synced to Windows Core Audio volume and peak levels.
- **Interaction & Controls**:
  - Click-through lock toggle with global hotkey (`Ctrl + Alt + L`).
  - Hover toolbar (when unlocked) for quick mode switching, lock, settings, and hide-to-tray.
  - `Ctrl + Mouse Wheel` to adjust font size directly.
  - System tray menu with hover-expandable **Display Lines** submenu (`Single` / `Two` / `Multi`).
  - Persistent settings stored in `config.json`.
- **Language Support**: Built-in **English** (default) and **Traditional Chinese (`中文`)**, switchable at the bottom of the Settings window.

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
- `config.json` (default settings, English UI)

---

# Spotify Lyrics Overlay v1.0.0（繁體中文）

一款輕量的 Windows Spotify 桌面歌詞懸浮工具，採用 C++ SMTC 後端與 C# WPF 前端，支援 **液態玻璃（Liquid Glass）**／**壓克力（Acrylic）** 材質與 LRCLIB 即時歌詞同步。

---

## 功能說明

- **即時播放資訊同步**：透過 Windows System Media Transport Controls（`SmtcReader.exe`）讀取目前播放曲目、狀態、進度與總時長。
- **實時與純文字歌詞（LRCLIB、Musixmatch）**：
  - 自動抓取並快取 LRCLIB、Musixmatch 歌詞。
  - 實時歌詞支援 **漸層**、**呼吸燈**、**高亮** 三種當前句效果。
  - 非實時純文字歌詞支援全白字體平滑垂直滾動（無過渡漸變動畫），可自訂滾動時間（預設依歌曲長度）。
- **顯示模式**：
  - 可切換 **靈動島** 與 **純歌詞** 懸浮顯示。
  - 支援 **單行**、**雙行**、**多行（1–9 行）** 版面，兩種顯示模式皆套用歌詞寬度自適應調整與超長歌詞平滑橫向滾動。
- **材質與視覺**：
  - 預設 **液態玻璃（Liquid Glass）**（可調整折射高光強度），並可切換為 **壓克力（Acrylic）**。
  - 可調整背景通透度、邊緣內柔光邊框強度、主／副字體大小與時間軸偏移。
  - 左側音量律動圖示隨系統媒體音量與即時音訊峰值由中央往上下兩側伸縮。
- **操作與互動**：
  - 全域快捷鍵 `Ctrl + Alt + L` 切換滑鼠穿透鎖定。
  - 未鎖定時懸停右側可快速切換模式、鎖定、開啟設定與縮小至系統匣；`Ctrl + 滾輪` 可即時調整字體大小。
  - 系統匣程式名稱為 `Spotify Lyrics Overlay`，懸停「切換顯示行數」可展開 **單行 / 雙行 / 多行** 子選單。
  - 設定自動儲存於 `config.json`。
- **語言切換**：內建 **EN（發佈版預設）** 與 **中文**，可在設定視窗最底部即時切換。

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
- `config.json`（預設設定檔）
