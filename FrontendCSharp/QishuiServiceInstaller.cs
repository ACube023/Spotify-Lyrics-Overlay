using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading.Tasks;

namespace SpotifyLyricsIsland
{
    public sealed class QishuiServiceInstaller : IDisposable
    {
        private static readonly string LocalRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SpotifyLyricsIsland", "qishui-api");

        private Process? _proc;
        private int _restarts;
        private bool _disposed;
        private readonly System.Threading.SemaphoreSlim _startGate = new(1, 1);

        public int Port { get; private set; } = 3300;
        public string BaseUrl => $"http://127.0.0.1:{Port}";
        public bool IsRunning => _proc != null && !_proc.HasExited;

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

        /// <summary>
        /// 依序：設定指定路徑 → 執行檔旁 tools/qishui-api → 上一層 tools/qishui-api → LocalAppData → 自動下載安裝
        /// </summary>
        public async Task<bool> EnsureInstalledAndRunningAsync(
            string? customPath, bool allowAutoInstall, IProgress<string>? progress = null)
        {
            await _startGate.WaitAsync();
            try
            {
                string? node = FindNode();
                if (node == null) return false;

                int? healthyPort = await FindHealthyPortAsync(3300, 3310);
                if (healthyPort.HasValue)
                {
                    Port = healthyPort.Value;
                    return true;
                }

                var candidates = new[]
                {
                    customPath ?? "",
                    Path.Combine(AppContext.BaseDirectory, "tools", "qishui-api"),
                    Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "tools", "qishui-api")),
                    LocalRoot
                };

                bool foundExistingWithModules = false;
                foreach (var dir in candidates)
                {
                    if (string.IsNullOrWhiteSpace(dir) || !HasEntryScript(dir)) continue;

                    PatchUpstreamServerBug(dir);
                    if (Directory.Exists(Path.Combine(dir, "node_modules")))
                        foundExistingWithModules = true;

                    if (await StartAsync(node, dir)) return true;
                }

                // 若本地已存在完整目錄但啟動失敗，不再重複下載覆蓋造成卡死
                if (foundExistingWithModules || !allowAutoInstall) return false;

                progress?.Report("正在下載汽水本機服務…");
                try
                {
                    Directory.CreateDirectory(LocalRoot);
                    using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
                    byte[] zip = await http.GetByteArrayAsync(
                        "https://codeload.github.com/guowenye/qishui-api/zip/refs/heads/main");

                    string zipPath = Path.Combine(LocalRoot, "src.zip");
                    await File.WriteAllBytesAsync(zipPath, zip);

                    progress?.Report("正在解壓汽水本機服務…");
                    ZipFile.ExtractToDirectory(zipPath, LocalRoot, overwriteFiles: true);
                    File.Delete(zipPath);

                    string extracted = Directory.GetDirectories(LocalRoot, "qishui-api-*").FirstOrDefault() ?? LocalRoot;
                    if (extracted != LocalRoot)
                    {
                        foreach (string f in Directory.GetFiles(extracted, "*", SearchOption.AllDirectories))
                        {
                            string dest = Path.Combine(LocalRoot, Path.GetRelativePath(extracted, f));
                            string? destDir = Path.GetDirectoryName(dest);
                            if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);
                            File.Copy(f, dest, true);
                        }
                        try { Directory.Delete(extracted, recursive: true); } catch { }
                    }

                    PatchUpstreamServerBug(LocalRoot);

                    progress?.Report("正在安裝汽水服務相依套件…");
                    if (!await RunNpmAsync(LocalRoot, "ci --ignore-scripts"))
                        return false;

                    return HasEntryScript(LocalRoot) && await StartAsync(node, LocalRoot);
                }
                catch
                {
                    return false;
                }
            }
            finally
            {
                _startGate.Release();
            }
        }

        private static string? GetEntryArg(string dir)
        {
            if (File.Exists(Path.Combine(dir, "app.js"))) return "app.js";
            if (File.Exists(Path.Combine(dir, "src", "index.js"))) return "src/index.js";
            return null;
        }

        private static bool HasEntryScript(string dir) => GetEntryArg(dir) != null;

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

            for (int p = 3300; p <= 3310; p++)
            {
                if (await IsPortFreeAsync(p) && await LaunchAsync(node, dir, entryArg, p))
                {
                    Port = p;
                    return true;
                }
            }
            return false;
        }

        public static async Task<int?> FindHealthyPortAsync(int startPort = 3300, int endPort = 3310)
        {
            var tasks = Enumerable.Range(startPort, endPort - startPort + 1)
                .Select(async p => (Port: p, Ok: await IsHealthyAsync(p)));
            var results = await Task.WhenAll(tasks);
            var hit = results.FirstOrDefault(r => r.Ok);
            return hit.Ok ? hit.Port : null;
        }

        private async Task<bool> LaunchAsync(string node, string dir, string entryArg, int port)
        {
            try
            {
                var psi = new ProcessStartInfo(node, entryArg)
                {
                    WorkingDirectory = dir,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.Environment["HOST"] = "127.0.0.1";
                psi.Environment["PORT"] = port.ToString();

                var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
                proc.Exited += (_, _) =>
                {
                    if (!_disposed) _ = RestartAsync(node, dir);
                };
                proc.Start();
                _proc = proc;

                for (int i = 0; i < 20; i++)
                {
                    await Task.Delay(300);
                    if (await IsHealthyAsync(port)) return true;
                }
            }
            catch { }
            return false;
        }

        private async Task RestartAsync(string node, string dir)
        {
            if (_disposed || _restarts++ >= 5) return;
            await Task.Delay(TimeSpan.FromSeconds(Math.Min(30, 2 * _restarts)));
            if (!_disposed) await StartAsync(node, dir);
        }

        private static string? FindNode()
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
                    string outLine = p.StandardOutput.ReadLine() ?? "";
                    p.WaitForExit(2000);
                    if (p.ExitCode == 0 && File.Exists(outLine.Trim()))
                        return outLine.Trim();
                }
            }
            catch { }
            return null;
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

        private static async Task<bool> IsPortFreeAsync(int port)
        {
            try
            {
                using var t = new TcpClient();
                var connect = t.ConnectAsync("127.0.0.1", port);
                var completed = await Task.WhenAny(connect, Task.Delay(250));
                return completed != connect || !t.Connected;
            }
            catch
            {
                return true;
            }
        }

        public static async Task<bool> IsHealthyAsync(int port)
        {
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromMilliseconds(350) };
                using var resp = await http.GetAsync($"http://127.0.0.1:{port}/health");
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
