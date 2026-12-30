# Spotify Lyrics Overlay v1.0.2

## English

What's new compared to **v1.0.1**:

### New Features
- **6-Source Automatic Lyric System**: Added **QQ Music (QRC)**, **NetEase Cloud Music (YRC)**, **Kugou (KRC)**, and local **Qishui** API support alongside **LRCLIB** and **Musixmatch**, with unified LRCLIB-compatible cleaning (removing credits/disclaimers/extra noise).
- **Zero-Config Automation (`SourceHealthRegistry` & `CredentialBroker`)**: Parallel startup health probing, dynamic ranking by word-sync capability / health score / P50 latency, circuit breaker cooldown on repeated failures, and automatic anonymous credential provisioning & renewal (NetEase + QQ 403 fallback).
- **Drag-and-Drop Source Ordering**: Reorder lyric providers directly in Settings by dragging cards with a single shared glowing insertion bar (hidden when dropped back at the original slot) and a per-source enable/disable toggle. Default order: `QQ Music → NetEase → Kugou → Qishui → LRCLIB → Musixmatch`.
- **Self-Check & One-Click Repair**: Added `DependencyDialog` and `DependencyService` to detect missing components or failed local `qishui-api` startup and offer one-click install/repair, plus an optional silent startup self-check toggle (default OFF).
- **Traditional / Simplified Chinese Conversion**: Optional auto-conversion (default OFF) with instant live preview (`Original` / `Traditional` / `Simplified`).
- **Timing Offset Learning**: Per-source baseline offsets with `Ctrl + Alt + Left / Right` (±10 ms) fine-tuning.

### Improvements & Fixes
- **Smooth Per-Word Gradient Animation**: Adaptive per-word gradient sweep velocity for smoother real-time rendering without stuttering; renamed the setting label to **Word-by-Word Lyrics**.
- **LRCLIB Word-Sync Priority**: When LRCLIB provides word-synced lyrics, it now takes precedence over line-synced results.
- **Local `qishui-api` Auto-Patch & Stability**: Automatically patches the upstream `server.js` crash bug (`reject is not defined`), uses fast parallel port probing, and prevents track-change deadlocks that could get stuck on title/artist.

### Requirements
- Windows 10 / 11 (x64)
- [.NET 8.0 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/8.0)

---

## 繁體中文

相較於 **v1.0.1** 的更新內容：

### 新增功能
- **六大歌詞來源與格式統一**：新增 **QQ 音樂（QRC）**、**網易雲音樂（YRC）**、**酷狗音樂（KRC）** 與本機 **汽水音樂** 服務（搭配原有 **LRCLIB** 與 **Musixmatch**），並自動移除聲明、製作名單等多餘字樣整合為統一格式。
- **全自動探測與憑證代管**：新增 `SourceHealthRegistry`（啟動並行探測、依逐字能力／健康分／延遲動態排序、連續失敗熔斷冷卻）與 `CredentialBroker`（網易雲匿名憑證自動申請續期、QQ 403 自動補齊 Cookie）。
- **模組拖曳排序與停用切換**：設定頁支援上下拖曳調整來源順序，拖曳時兩模組間僅顯示單一發光提示條（放回原位置不顯示），並可點擊圖示停用／啟用來源。預設順序：`QQ 音樂 → 網易雲音樂 → 酷狗音樂 → 汽水音樂 → LRCLIB → Musixmatch`。
- **環境自檢與一鍵修復**：新增 `DependencyDialog` 與 `DependencyService`，於首次開啟缺檔或汽水服務啟動失敗時彈出一鍵安裝／修復視窗；設定頁新增「啟動靜默自檢」開關（預設關閉）。
- **簡繁體自動轉換**：預設關閉，開啟後可選擇 **繁體** 或 **简体**，歌詞即時自動轉換。
- **時間軸偏移記憶**：各來源內建基線偏移，支援 `Ctrl + Alt + ← / →`（±10 ms）微調並自動學習記憶。

### 優化與修正
- **逐字平滑漸層動畫**：改為逐字即時調整漸層速度以消除跳動卡頓感，並將設定名稱更名為 **「啟用逐字歌詞」**。
- **LRCLIB 逐字優先**：若 LRCLIB 具備逐字同步（word-synced）內容，將優先於行同步顯示。
- **汽水服務與切歌穩定性修正**：自動修補上游 `qishui-api` `server.js` 啟動崩潰問題，改用並行快速埠號探測，並修正切換歌曲後偶發卡在標題與作者無歌詞的死鎖問題。

### 系統需求
- Windows 10 / 11（x64）
- [.NET 8.0 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/8.0)
