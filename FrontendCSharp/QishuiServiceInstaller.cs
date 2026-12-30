using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SpotifyLyricsIsland
{
    public sealed class QishuiServiceInstaller : IDisposable
    {
        public static readonly string LocalRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SpotifyLyricsIsland", "qishui-api");

        private const string UpstreamZipUrl =
            "https://codeload.github.com/guowenye/qishui-api/zip/refs/heads/main";

        private static readonly HttpClient HealthHttp = new()
        {
            Timeout = TimeSpan.FromMilliseconds(500)
        };

        private Process? _proc;
        private int _restarts;
        private bool _disposed;
        private readonly SemaphoreSlim _startGate = new(1, 1);

        public int Port { get; private set; } = 3300;
        public string BaseUrl => $"http://127.0.0.1:{Port}";
        public bool IsRunning => _proc != null && !_proc.HasExited;
        public string? LastError { get; private set; }

        /// <summary>
        /// 自動修補上游 guowenye/qishui-api server.js 的 `reject is not defined` 缺陷
        /// </summary>
        public static void PatchUpstreamServerBug(string dir)
        {
            try
            {
                string serverJs = Path.Combine(dir, "server.js");
                if (!File.Exists(serverJs)) return;
                string content = File.ReadAllText(serverJs);
                const string buggy = "return new Promise((resolve) => {";
                const string fixedLine = "return new Promise((resolve, reject) => {";
                if (content.Contains(buggy) && content.Contains("server.once('error', reject)"))
                {
                    File.WriteAllText(serverJs, content.Replace(buggy, fixedLine));
                }
            }
            catch { }
        }

        public static bool HasEntryScript(string dir) => GetEntryArg(dir) != null;

        public static bool HasNodeModules(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return false;
            string nm = Path.Combine(dir, "node_modules");
            if (!Directory.Exists(nm)) return false;
            // 確認關鍵相依套件已完整解壓，避免把中斷殘留的空資料夾誤判為已安裝
            return Directory.Exists(Path.Combine(nm, "express"))
                && Directory.Exists(Path.Combine(nm, "dotenv"));
        }

        /// <summary>
        /// 依序：設定指定路徑 → 執行檔旁 tools/qishui-api → 上一層 tools/qishui-api → LocalAppData → 自動下載安裝
        /// </summary>
        public async Task<bool> EnsureInstalledAndRunningAsync(
            string? customPath, bool allowAutoInstall, IProgress<string>? progress = null)
        {
            LastError = null;
            await _startGate.WaitAsync();
            try
            {
                string? node = FindNode();
                if (node == null)
                {
                    LastError = "未偵測到 Node.js (node.exe)。";
                    return false;
                }

                // 1. 快速檢查是否已有健康運作中的服務（使用系統監聽埠清單，無人監聽時 <1ms 返回）
                int? healthyPort = await FindHealthyPortAsync(3300, 3310);
                if (healthyPort.HasValue)
                {
                    Port = healthyPort.Value;
                    return true;
                }

                var candidates = GetCandidateDirs(customPath);

                // 2. 先嘗試啟動「主程式 + node_modules 完整」的本地目錄
                string? existingDirWithoutModules = null;
                foreach (var dir in candidates)
                {
                    if (!HasEntryScript(dir)) continue;

                    PatchUpstreamServerBug(dir);
                    if (HasNodeModules(dir))
                    {
                        if (await StartAsync(node, dir))
                            return true;
                        // 已經找到完整目錄但啟動失敗，不再重複下載覆蓋造成卡頓
                        return false;
                    }

                    existingDirWithoutModules ??= dir;
                }

                if (!allowAutoInstall)
                {
                    LastError = existingDirWithoutModules != null
                        ? "已找到 qishui-api 但缺少 node_modules 相依套件。"
                        : "尚未安裝 qishui-api。";
                    return false;
                }

                // 3. 若已有原始碼目錄但缺 node_modules，直接補裝相依套件（不必重新下載）
                string targetDir = existingDirWithoutModules ?? LocalRoot;
                if (existingDirWithoutModules == null)
                {
                    progress?.Report("正在下載汽水本機服務…");
                    var (dlOk, dlErr) = await DownloadAndExtractAsync(targetDir);
                    if (!dlOk)
                    {
                        LastError = dlErr ?? "下載或解壓 qishui-api 失敗。";
                        progress?.Report(LastError);
                        return false;
                    }
                }

                PatchUpstreamServerBug(targetDir);

                if (!HasNodeModules(targetDir))
                {
                    progress?.Report("正在安裝汽水服務相依套件（npm）…");
                    var (npmOk, npmErr) = await RunNpmInstallAsync(targetDir, node, progress);
                    if (!npmOk)
                    {
                        LastError = npmErr ?? "npm 安裝相依套件失敗。";
                        progress?.Report(LastError);
                        return false;
                    }
                }

                progress?.Report("正在啟動汽水本機服務…");
                if (HasEntryScript(targetDir) && await StartAsync(node, targetDir))
                    return true;

                LastError ??= "汽水本機服務啟動失敗。";
                return false;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                return false;
            }
            finally
            {
                _startGate.Release();
            }
        }

        public static string[] GetCandidateDirs(string? customPath)
        {
            return new[]
            {
                customPath ?? "",
                Path.Combine(AppContext.BaseDirectory, "tools", "qishui-api"),
                Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "tools", "qishui-api")),
                LocalRoot
            }
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .Select(d =>
            {
                try { return Path.GetFullPath(d); } catch { return d; }
            })
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        }

        public static async Task<(bool Ok, string? Error)> DownloadAndExtractAsync(string targetDir)
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "sli-qishui-" + Guid.NewGuid().ToString("N"));
            string zipPath = Path.Combine(tempRoot, "qishui-api.zip");
            string extractDir = Path.Combine(tempRoot, "extract");

            try
            {
                Directory.CreateDirectory(tempRoot);
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("SpotifyLyricsIsland/1.0");

                using (var resp = await http.GetAsync(UpstreamZipUrl, HttpCompletionOption.ResponseHeadersRead))
                {
                    resp.EnsureSuccessStatusCode();
                    await using var netStream = await resp.Content.ReadAsStreamAsync();
                    await using var fs = File.Create(zipPath);
                    await netStream.CopyToAsync(fs);
                }

                ZipFile.ExtractToDirectory(zipPath, extractDir, overwriteFiles: true);
                string sourceRoot = Directory.GetDirectories(extractDir, "qishui-api-*").FirstOrDefault() ?? extractDir;

                Directory.CreateDirectory(targetDir);
                foreach (string f in Directory.GetFiles(sourceRoot, "*", SearchOption.AllDirectories))
                {
                    string rel = Path.GetRelativePath(sourceRoot, f);
                    // 不覆蓋使用者自訂的 .env
                    if (rel.Equals(".env", StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(targetDir, rel)))
                        continue;

                    string dest = Path.Combine(targetDir, rel);
                    string? destDir = Path.GetDirectoryName(dest);
                    if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);
                    File.Copy(f, dest, overwrite: true);
                }

                return (true, null);
            }
            catch (Exception ex)
            {
                return (false, $"下載或解壓失敗：{ex.Message}");
            }
            finally
            {
                try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { }
            }
        }

        private static string? GetEntryArg(string dir)
        {
            if (File.Exists(Path.Combine(dir, "app.js"))) return "app.js";
            if (File.Exists(Path.Combine(dir, "src", "index.js"))) return "src/index.js";
            return null;
        }

        private async Task<bool> StartAsync(string node, string dir)
        {
            string? entryArg = GetEntryArg(dir);
            if (entryArg == null) return false;

            int? healthyPort = await FindHealthyPortAsync();
            if (healthyPort.HasValue)
            {
                Port = healthyPort.Value;
                return true;
            }

            var listeningPorts = GetListeningPorts();
            for (int p = 3300; p <= 3310; p++)
            {
                if (listeningPorts.Contains(p)) continue;

                var (ok, fatalCrash, err) = await LaunchAsync(node, dir, entryArg, p);
                if (ok)
                {
                    Port = p;
                    return true;
                }
                if (fatalCrash)
                {
                    LastError = err ?? "qishui-api 啟動後立即結束。";
                    return false;
                }
            }
            LastError ??= "3300–3310 連接埠皆無法啟動 qishui-api。";
            return false;
        }

        private static HashSet<int> GetListeningPorts()
        {
            var set = new HashSet<int>();
            try
            {
                foreach (var ep in IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners())
                    set.Add(ep.Port);
            }
            catch { }
            return set;
        }

        public static async Task<int?> FindHealthyPortAsync(int startPort = 3300, int endPort = 3310)
        {
            var listening = GetListeningPorts();
            var candidates = Enumerable.Range(startPort, endPort - startPort + 1)
                .Where(p => listening.Contains(p))
                .ToList();

            // 沒有任何埠在監聽時立即返回（避免在 Windows 上對未開啟埠發送 11 次 HTTP 請求造成卡頓）
            if (candidates.Count == 0) return null;

            var tasks = candidates.Select(async p => (Port: p, Ok: await IsHealthyAsync(p)));
            var results = await Task.WhenAll(tasks);
            var hit = results.FirstOrDefault(r => r.Ok);
            return hit.Ok ? hit.Port : null;
        }

        private async Task<(bool Ok, bool FatalCrash, string? Error)> LaunchAsync(
            string node, string dir, string entryArg, int port)
        {
            var stderrSb = new StringBuilder();
            bool startupCompleted = false;

            try
            {
                var psi = new ProcessStartInfo(node, entryArg)
                {
                    WorkingDirectory = dir,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = false
                };
                psi.Environment["HOST"] = "127.0.0.1";
                psi.Environment["PORT"] = port.ToString();

                var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
                proc.ErrorDataReceived += (_, e) =>
                {
                    if (!string.IsNullOrWhiteSpace(e.Data) && stderrSb.Length < 1024)
                        stderrSb.AppendLine(e.Data);
                };
                proc.Exited += (_, _) =>
                {
                    // 僅在「成功啟動後意外崩潰」才重啟，避免啟動失敗時狂開背景重試
                    if (startupCompleted && !_disposed)
                        _ = RestartAsync(node, dir);
                };

                proc.Start();
                proc.BeginErrorReadLine();
                _proc = proc;

                for (int i = 0; i < 20; i++)
                {
                    if (proc.HasExited)
                    {
                        string errText = stderrSb.ToString().Trim();
                        bool isPortConflict = errText.Contains("EADDRINUSE", StringComparison.OrdinalIgnoreCase);
                        string shortErr = string.IsNullOrWhiteSpace(errText)
                            ? $"node 退出碼 {proc.ExitCode}"
                            : FirstUsefulLine(errText);
                        return (false, !isPortConflict, shortErr);
                    }

                    await Task.Delay(250);
                    if (await IsHealthyAsync(port))
                    {
                        startupCompleted = true;
                        return (true, false, null);
                    }
                }

                return (false, false, "等待 /health 回應逾時。");
            }
            catch (Exception ex)
            {
                return (false, true, ex.Message);
            }
        }

        private async Task RestartAsync(string node, string dir)
        {
            if (_disposed || _restarts++ >= 5) return;
            await Task.Delay(TimeSpan.FromSeconds(Math.Min(30, 2 * _restarts)));
            if (!_disposed) await StartAsync(node, dir);
        }

        public static string? FindNode()
        {
            foreach (string candidate in new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs", "node.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "nodejs", "node.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "nodejs", "node.exe")
            })
            {
                if (File.Exists(candidate)) return candidate;
            }

            return WhereFirst("node.exe");
        }

        public static string? FindNpm(string? nodePath = null)
        {
            if (!string.IsNullOrWhiteSpace(nodePath))
            {
                string? nodeDir = Path.GetDirectoryName(nodePath);
                if (!string.IsNullOrEmpty(nodeDir))
                {
                    string sibling = Path.Combine(nodeDir, "npm.cmd");
                    if (File.Exists(sibling)) return sibling;
                }
            }

            foreach (string candidate in new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs", "npm.cmd"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "nodejs", "npm.cmd"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "nodejs", "npm.cmd")
            })
            {
                if (File.Exists(candidate)) return candidate;
            }

            return WhereFirst("npm.cmd");
        }

        private static string? WhereFirst(string fileName)
        {
            try
            {
                var psi = new ProcessStartInfo("where.exe", fileName)
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true
                };
                using var p = Process.Start(psi);
                if (p != null)
                {
                    string outLine = p.StandardOutput.ReadLine() ?? "";
                    p.WaitForExit(1500);
                    string trimmed = outLine.Trim();
                    if (p.ExitCode == 0 && File.Exists(trimmed))
                        return trimmed;
                }
            }
            catch { }
            return null;
        }

        public static async Task<(bool Ok, string? Error)> RunNpmInstallAsync(
            string dir, string? nodePath = null, IProgress<string>? progress = null)
        {
            nodePath ??= FindNode();
            string? npmPath = FindNpm(nodePath);
            if (npmPath == null)
                return (false, "找不到 npm.cmd，請確認 Node.js 已完整安裝。");

            bool hasLock = File.Exists(Path.Combine(dir, "package-lock.json"));
            string firstArgs = hasLock
                ? "ci --ignore-scripts --no-audit --no-fund"
                : "install --ignore-scripts --no-audit --no-fund";

            var (ok, err) = await RunNpmCommandAsync(dir, npmPath, nodePath, firstArgs);
            if (ok && HasNodeModules(dir))
                return (true, null);

            if (hasLock)
            {
                progress?.Report("npm ci 失敗，改用 npm install 重試…");
                var fallback = await RunNpmCommandAsync(dir, npmPath, nodePath, "install --ignore-scripts --no-audit --no-fund");
                if (fallback.Ok && HasNodeModules(dir))
                    return (true, null);
                return (false, fallback.Error ?? err ?? "npm install 失敗。");
            }

            return (false, err ?? "npm install 失敗。");
        }

        private static async Task<(bool Ok, string? Error)> RunNpmCommandAsync(
            string dir, string npmPath, string? nodePath, string args)
        {
            var errSb = new StringBuilder();
            var outSb = new StringBuilder();
            try
            {
                var psi = new ProcessStartInfo(npmPath, args)
                {
                    WorkingDirectory = dir,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true
                };

                // 確保即使在剛用 winget 裝完 Node.js、目前程序 PATH 尚未更新的情況下，npm 仍能找到 node.exe
                if (!string.IsNullOrEmpty(nodePath))
                {
                    string? nodeDir = Path.GetDirectoryName(nodePath);
                    if (!string.IsNullOrEmpty(nodeDir))
                    {
                        string curPath = psi.Environment.TryGetValue("PATH", out var existing) && existing != null
                            ? existing
                            : Environment.GetEnvironmentVariable("PATH") ?? "";
                        if (!curPath.Contains(nodeDir, StringComparison.OrdinalIgnoreCase))
                            psi.Environment["PATH"] = nodeDir + ";" + curPath;
                    }
                }

                using var p = Process.Start(psi);
                if (p == null) return (false, "無法啟動 npm.cmd。");

                var outTask = p.StandardOutput.ReadToEndAsync();
                var errTask = p.StandardError.ReadToEndAsync();

                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
                try
                {
                    await p.WaitForExitAsync(cts.Token);
                }
                catch (OperationCanceledException)
                {
                    try { p.Kill(entireProcessTree: true); } catch { }
                    return (false, "npm 安裝逾時（超過 120 秒）。");
                }

                outSb.Append(await outTask);
                errSb.Append(await errTask);

                if (p.ExitCode == 0) return (true, null);

                string combined = errSb.Length > 0 ? errSb.ToString() : outSb.ToString();
                return (false, FirstUsefulLine(combined) ?? $"npm 退出碼 {p.ExitCode}");
            }
            catch (Exception ex)
            {
                return (false, ex.Message);
            }
        }

        private static string FirstUsefulLine(string text)
        {
            var lines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                            .Select(l => l.Trim())
                            .Where(l => !string.IsNullOrEmpty(l))
                            .ToList();
            string? errLine = lines.FirstOrDefault(l =>
                l.Contains("ERR!", StringComparison.OrdinalIgnoreCase) ||
                l.Contains("Error:", StringComparison.OrdinalIgnoreCase) ||
                l.Contains("Cannot find module", StringComparison.OrdinalIgnoreCase));
            return errLine ?? lines.FirstOrDefault() ?? "未知錯誤";
        }

        public static async Task<bool> IsHealthyAsync(int port)
        {
            try
            {
                using var resp = await HealthHttp.GetAsync($"http://127.0.0.1:{port}/health");
                return resp.IsSuccessStatusCode;
            }
            catch
            {
                return false;
            }
        }

        public void Dispose()
        {
            _disposed = true;
            try
            {
                if (_proc != null && !_proc.HasExited)
                    _proc.Kill(entireProcessTree: true);
            }
            catch { }
            _proc?.Dispose();
            _proc = null;
        }
    }
}
