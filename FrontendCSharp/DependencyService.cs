using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace SpotifyLyricsIsland
{
    public sealed class DependencyStatus
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Detail { get; set; } = "";
        public bool IsOk { get; set; }
        public bool IsWarning { get; set; }
        public bool CanAutoFix { get; set; }
    }

    public static class DependencyService
    {
        public static string LocalQishuiRoot => QishuiServiceInstaller.LocalRoot;

        public static async Task<List<DependencyStatus>> CheckAllAsync(AppSettings settings, QishuiServiceInstaller? installer = null)
        {
            bool isEn = settings.Language == "en";

            // 將磁碟與 where.exe 檢查移到背景執行緒，避免卡住 UI
            var (smtcOk, nodePath, qishuiDir, hasModules) = await Task.Run(() =>
            {
                string smtcPath = Path.Combine(AppContext.BaseDirectory, "SmtcReader.exe");
                bool sOk = File.Exists(smtcPath);
                string? nPath = QishuiServiceInstaller.FindNode();
                string? qDir = FindQishuiDir(settings.QishuiServicePath);
                bool hMod = qDir != null && QishuiServiceInstaller.HasNodeModules(qDir);
                return (sOk, nPath, qDir, hMod);
            });

            var list = new List<DependencyStatus>
            {
                new DependencyStatus
                {
                    Id = "smtc",
                    Name = isEn ? "SMTC Backend (SmtcReader.exe)" : "SMTC 音樂偵測後端 (SmtcReader.exe)",
                    Detail = smtcOk
                        ? (isEn ? "Found in app folder" : "已就緒")
                        : (isEn ? "Missing — rebuild with build.bat or download full release" : "遺失 — 請執行 build.bat 編譯或下載完整發布包"),
                    IsOk = smtcOk,
                    CanAutoFix = false
                },
                new DependencyStatus
                {
                    Id = "node",
                    Name = isEn ? "Node.js Runtime" : "Node.js 執行環境",
                    Detail = nodePath != null
                        ? nodePath
                        : (isEn ? "Not installed (required for local Qishui API)" : "未安裝（汽水本機歌詞服務需要）"),
                    IsOk = nodePath != null,
                    CanAutoFix = true
                }
            };

            bool hasEntry = qishuiDir != null;
            list.Add(new DependencyStatus
            {
                Id = "qishui-files",
                Name = isEn ? "Qishui Local API Files" : "汽水本機 API 檔案與相依套件",
                Detail = hasEntry && hasModules
                    ? qishuiDir!
                    : hasEntry
                        ? (isEn ? $"Dependencies missing in {qishuiDir}" : "已找到主程式但缺少 node_modules 相依套件")
                        : (isEn ? "Not installed — click Repair to auto-download" : "尚未安裝 — 點擊「一鍵安裝 / 修復」自動下載"),
                IsOk = hasEntry && hasModules,
                IsWarning = hasEntry && !hasModules,
                CanAutoFix = true
            });

            // 汽水本機服務連線狀態（透過 GetActiveTcpListeners 瞬時過濾，無人監聽時 <1ms 返回）
            int? healthyPort = await QishuiServiceInstaller.FindHealthyPortAsync(3300, 3310);
            bool serviceRunning = healthyPort.HasValue;

            list.Add(new DependencyStatus
            {
                Id = "qishui-service",
                Name = isEn ? "Qishui Local Service Status" : "汽水本機服務連線狀態",
                Detail = serviceRunning
                    ? (isEn ? $"Running locally (port {healthyPort})" : $"服務運作中（連接埠 {healthyPort}）")
                    : (isEn ? "Not running — will auto-start after repair" : "未啟動 — 修復時將自動啟動"),
                IsOk = serviceRunning,
                IsWarning = !serviceRunning && hasEntry && hasModules,
                CanAutoFix = true
            });

            return list;
        }

        public static bool HasMissingOrFailed(List<DependencyStatus> statuses)
        {
            return statuses.Any(s => !s.IsOk);
        }

        public static async Task<bool> InstallOrRepairAllAsync(
            AppSettings settings,
            QishuiServiceInstaller installer,
            IProgress<string>? progress = null)
        {
            bool isEn = settings.Language == "en";

            // 1. 若缺少 Node.js，嘗試用 winget 自動安裝
            string? nodePath = await Task.Run(QishuiServiceInstaller.FindNode);
            if (nodePath == null)
            {
                progress?.Report(isEn ? "Installing Node.js LTS via winget…" : "正在透過 winget 安裝 Node.js LTS…");
                bool installedNode = await TryInstallNodeViaWingetAsync();
                nodePath = await Task.Run(QishuiServiceInstaller.FindNode);
                if (!installedNode || nodePath == null)
                {
                    progress?.Report(isEn
                        ? "Node.js auto-install failed. Please install Node.js LTS manually from nodejs.org."
                        : "自動安裝 Node.js 失敗，請至 nodejs.org 手動安裝 LTS 版本後再試。");
                    return false;
                }
            }

            // 2. 若找到 qishui-api 目錄但缺 node_modules，直接補裝套件並檢查結果
            string? existingDir = await Task.Run(() => FindQishuiDir(settings.QishuiServicePath));
            if (existingDir != null && !QishuiServiceInstaller.HasNodeModules(existingDir))
            {
                progress?.Report(isEn ? "Installing qishui-api dependencies…" : "正在安裝汽水 API 相依套件…");
                var (npmOk, npmErr) = await QishuiServiceInstaller.RunNpmInstallAsync(existingDir, nodePath, progress);
                if (!npmOk)
                {
                    progress?.Report(isEn
                        ? $"Failed to install qishui-api dependencies: {npmErr}"
                        : $"安裝汽水 API 相依套件失敗：{npmErr}");
                    return false;
                }
            }

            // 3. 呼叫安裝器自動下載 / 補齊 / 啟動
            progress?.Report(isEn ? "Ensuring Qishui local API is installed and running…" : "正在檢查並啟動汽水本機 API…");
            bool ok = await installer.EnsureInstalledAndRunningAsync(
                settings.QishuiServicePath,
                allowAutoInstall: true,
                progress: progress);

            if (!ok && !string.IsNullOrWhiteSpace(installer.LastError))
            {
                progress?.Report(isEn
                    ? $"Repair failed: {installer.LastError}"
                    : $"修復失敗：{installer.LastError}");
            }

            return ok;
        }

        private static string? FindQishuiDir(string? customPath)
        {
            foreach (var dir in QishuiServiceInstaller.GetCandidateDirs(customPath))
            {
                if (QishuiServiceInstaller.HasEntryScript(dir))
                    return dir;
            }
            return null;
        }

        public static string? FindNode() => QishuiServiceInstaller.FindNode();

        private static async Task<bool> TryInstallNodeViaWingetAsync()
        {
            try
            {
                var psi = new ProcessStartInfo("winget",
                    "install --id OpenJS.NodeJS.LTS -e --accept-source-agreements --accept-package-agreements --silent")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using var p = Process.Start(psi);
                if (p == null) return false;
                await p.WaitForExitAsync();
                return p.ExitCode == 0 && QishuiServiceInstaller.FindNode() != null;
            }
            catch
            {
                return false;
            }
        }
    }
}
