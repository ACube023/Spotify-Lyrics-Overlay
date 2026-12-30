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
        public static readonly string LocalQishuiRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SpotifyLyricsIsland", "qishui-api");

        public static async Task<List<DependencyStatus>> CheckAllAsync(AppSettings settings, QishuiServiceInstaller? installer = null)
        {
            bool isEn = settings.Language == "en";
            var list = new List<DependencyStatus>();

            // 1. C++ SMTC 後端
            string smtcPath = Path.Combine(AppContext.BaseDirectory, "SmtcReader.exe");
            bool smtcOk = File.Exists(smtcPath);
            list.Add(new DependencyStatus
            {
                Id = "smtc",
                Name = isEn ? "SMTC Backend (SmtcReader.exe)" : "SMTC 音樂偵測後端 (SmtcReader.exe)",
                Detail = smtcOk
                    ? (isEn ? "Found in app folder" : "已就緒")
                    : (isEn ? "Missing — rebuild with build.bat or download full release" : "遺失 — 請執行 build.bat 編譯或下載完整發布包"),
                IsOk = smtcOk,
                CanAutoFix = false
            });

            // 2. Node.js 執行環境（汽水 API 需要）
            string? nodePath = FindNode();
            bool nodeOk = nodePath != null;
            list.Add(new DependencyStatus
            {
                Id = "node",
                Name = isEn ? "Node.js Runtime" : "Node.js 執行環境",
                Detail = nodeOk
                    ? nodePath!
                    : (isEn ? "Not installed (required for local Qishui API)" : "未安裝（汽水本機歌詞服務需要）"),
                IsOk = nodeOk,
                CanAutoFix = true
            });

            // 3. 汽水本機服務檔案與套件
            string? qishuiDir = FindQishuiDir(settings.QishuiServicePath);
            bool hasEntry = qishuiDir != null;
            bool hasModules = hasEntry && Directory.Exists(Path.Combine(qishuiDir!, "node_modules"));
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

            // 4. 汽水本機服務連線狀態（並行快速探測 3300..3310，避免逐埠逾時卡頓）
            bool serviceRunning = false;
            if (installer != null)
            {
                serviceRunning = await QishuiServiceInstaller.IsHealthyAsync(installer.Port);
            }
            if (!serviceRunning)
            {
                serviceRunning = (await QishuiServiceInstaller.FindHealthyPortAsync(3300, 3310)).HasValue;
            }

            list.Add(new DependencyStatus
            {
                Id = "qishui-service",
                Name = isEn ? "Qishui Local Service Status" : "汽水本機服務連線狀態",
                Detail = serviceRunning
                    ? (isEn ? "Running locally" : "服務運作中")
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
            if (FindNode() == null)
            {
                progress?.Report(isEn ? "Installing Node.js LTS via winget…" : "正在透過 winget 安裝 Node.js LTS…");
                bool installedNode = await TryInstallNodeViaWingetAsync();
                if (!installedNode)
                {
                    progress?.Report(isEn
                        ? "Node.js auto-install failed. Please install Node.js LTS manually from nodejs.org."
                        : "自動安裝 Node.js 失敗，請至 nodejs.org 手動安裝 LTS 版本後再試。");
                    return false;
                }
            }

            // 2. 若找到 qishui-api 目錄但缺 node_modules，先嘗試補裝套件
            string? existingDir = FindQishuiDir(settings.QishuiServicePath);
            if (existingDir != null && !Directory.Exists(Path.Combine(existingDir, "node_modules")))
            {
                progress?.Report(isEn ? "Installing qishui-api dependencies…" : "正在安裝汽水 API 相依套件…");
                await RunNpmAsync(existingDir, "ci --ignore-scripts");
            }

            // 3. 呼叫安裝器自動下載 / 補齊 / 啟動
            progress?.Report(isEn ? "Ensuring Qishui local API is installed and running…" : "正在檢查並啟動汽水本機 API…");
            bool ok = await installer.EnsureInstalledAndRunningAsync(
                settings.QishuiServicePath,
                allowAutoInstall: true,
                progress: progress);

            return ok;
        }

        private static string? FindQishuiDir(string? customPath)
        {
            var candidates = new[]
            {
                customPath ?? "",
                Path.Combine(AppContext.BaseDirectory, "tools", "qishui-api"),
                Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "tools", "qishui-api")),
                LocalQishuiRoot
            };

            foreach (var dir in candidates)
            {
                if (string.IsNullOrWhiteSpace(dir)) continue;
                if (File.Exists(Path.Combine(dir, "app.js")) || File.Exists(Path.Combine(dir, "src", "index.js")))
                    return dir;
            }
            return null;
        }

        public static string? FindNode()
        {
            foreach (string candidate in new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs", "node.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "nodejs", "node.exe")
            })
            {
                if (File.Exists(candidate)) return candidate;
            }

            try
            {
                var psi = new ProcessStartInfo("where", "node")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true
                };
                using var p = Process.Start(psi);
                if (p != null)
                {
                    string line = p.StandardOutput.ReadLine() ?? "";
                    p.WaitForExit(2000);
                    if (p.ExitCode == 0 && File.Exists(line.Trim()))
                        return line.Trim();
                }
            }
            catch { }
            return null;
        }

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
                return p.ExitCode == 0 && FindNode() != null;
            }
            catch
            {
                return false;
            }
        }

        private static async Task<bool> RunNpmAsync(string dir, string args)
        {
            try
            {
                var psi = new ProcessStartInfo("npm.cmd", args)
                {
                    WorkingDirectory = dir,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using var p = Process.Start(psi);
                if (p == null) return false;
                await p.WaitForExitAsync();
                return p.ExitCode == 0;
            }
            catch
            {
                return false;
            }
        }
    }
}
