using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace SpotifyLyricsIsland
{
    public sealed record QishuiTrack(string TrackId, string Title, string Artist);

    public sealed class QishuiService : IDisposable
    {
        private readonly AppSettings _settings;
        private readonly QishuiServiceInstaller? _installer;
        private readonly HttpClient _http;
        private Process? _managedProcess;
        private bool _probed;
        private bool _available;
        private string _lastBaseUrl = "";
        private string _lastServicePath = "";

        public QishuiService(AppSettings settings, QishuiServiceInstaller? installer = null)
        {
            _settings = settings;
            _installer = installer;
            var handler = new SocketsHttpHandler
            {
                AutomaticDecompression = DecompressionMethods.All,
                PooledConnectionLifetime = TimeSpan.FromMinutes(2)
            };
            _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(8) };
        }

        private string BaseUrl
        {
            get
            {
                if (_installer != null)
                    return _installer.BaseUrl.TrimEnd('/');
                return (string.IsNullOrWhiteSpace(_settings.QishuiServiceUrl)
                    ? "http://127.0.0.1:3300"
                    : _settings.QishuiServiceUrl.Trim()).TrimEnd('/');
            }
        }

        public async Task<bool> EnsureRunningAsync()
        {
            if (_installer != null)
            {
                // 取詞期間僅做快速健康檢查，不阻塞全域取詞管線去下載或安裝
                return await QishuiServiceInstaller.IsHealthyAsync(_installer.Port);
            }

            string baseUrl = BaseUrl;
            string svcPath = (_settings.QishuiServicePath ?? "").Trim();
            if (_probed && baseUrl == _lastBaseUrl && svcPath == _lastServicePath)
            {
                if (_available && (_managedProcess == null || !_managedProcess.HasExited))
                    return true;
                if (!_available)
                    return false;
            }

            _lastBaseUrl = baseUrl;
            _lastServicePath = svcPath;
            _probed = true;

            if (await PingHealthAsync(baseUrl))
            {
                _available = true;
                return true;
            }

            if (_settings.QishuiAutoStart && !string.IsNullOrEmpty(svcPath))
            {
                string entryArg = "app.js";
                string entryScript = Path.Combine(svcPath, "app.js");
                if (!File.Exists(entryScript))
                {
                    entryArg = "src/index.js";
                    entryScript = Path.Combine(svcPath, "src", "index.js");
                }
                if (File.Exists(entryScript))
                {
                    try
                    {
                        int port = 3300;
                        if (Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) && uri.Port > 0)
                            port = uri.Port;

                        var psi = new ProcessStartInfo
                        {
                            FileName = "node",
                            Arguments = entryArg,
                            WorkingDirectory = svcPath,
                            UseShellExecute = false,
                            CreateNoWindow = true
                        };
                        psi.Environment["HOST"] = "127.0.0.1";
                        psi.Environment["PORT"] = port.ToString();

                        _managedProcess = Process.Start(psi);

                        for (int i = 0; i < 20; i++)
                        {
                            await Task.Delay(300);
                            if (await PingHealthAsync(baseUrl))
                            {
                                _available = true;
                                return true;
                            }
                        }
                    }
                    catch { }
                }
            }

            _available = false;
            return false;
        }

        private async Task<bool> PingHealthAsync(string baseUrl)
        {
            try
            {
                using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromMilliseconds(1500));
                using var resp = await _http.GetAsync($"{baseUrl}/health", cts.Token);
                return resp.IsSuccessStatusCode;
            }
            catch
            {
                return false;
            }
        }

        public async Task<List<QishuiTrack>> SearchAsync(string keyword)
        {
            var results = new List<QishuiTrack>();
            if (string.IsNullOrWhiteSpace(keyword)) return results;

            string url = $"{BaseUrl}/search?keywords={Uri.EscapeDataString(keyword)}&source_strategy=public_candidates&count=10";
            using var resp = await _http.GetAsync(url);
            if (!resp.IsSuccessStatusCode) return results;

            string json = await resp.Content.ReadAsStringAsync();
            return ParseSearchJson(json);
        }

        public async Task<List<LyricLine>> FetchLyricAsync(string trackId)
        {
            if (string.IsNullOrWhiteSpace(trackId)) return new List<LyricLine>();

            string url = $"{BaseUrl}/lyric?track_id={Uri.EscapeDataString(trackId)}";
            using var resp = await _http.GetAsync(url);
            if (!resp.IsSuccessStatusCode) return new List<LyricLine>();

            string json = await resp.Content.ReadAsStringAsync();
            return ParseLyricJson(json);
        }

        public static List<QishuiTrack> ParseSearchJson(string json)
        {
            var results = new List<QishuiTrack>();
            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                using var doc = JsonDocument.Parse(json);
                WalkSearchElement(doc.RootElement, results, seenIds);
            }
            catch { }
            return results;
        }

        private static void WalkSearchElement(JsonElement el, List<QishuiTrack> results, HashSet<string> seenIds)
        {
            if (el.ValueKind == JsonValueKind.Object)
            {
                string id = TryGetIdString(el);
                string title = TryGetFirstString(el, "title", "name", "track_name");

                if (id.Length > 8 && !string.IsNullOrWhiteSpace(title) && seenIds.Add(id))
                {
                    string artist = ExtractArtists(el);
                    results.Add(new QishuiTrack(id, title, artist));
                }

                foreach (var prop in el.EnumerateObject())
                    WalkSearchElement(prop.Value, results, seenIds);
            }
            else if (el.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in el.EnumerateArray())
                    WalkSearchElement(item, results, seenIds);
            }
        }

        private static string TryGetIdString(JsonElement obj)
        {
            foreach (var key in new[] { "id", "track_id", "trackId" })
            {
                if (!obj.TryGetProperty(key, out var prop)) continue;
                // 全程 string，不得經過 double（避免 19 位數精度遺失）
                if (prop.ValueKind == JsonValueKind.String)
                    return prop.GetString() ?? "";
                if (prop.ValueKind == JsonValueKind.Number)
                    return prop.GetRawText();
            }
            return "";
        }

        private static string TryGetFirstString(JsonElement obj, params string[] keys)
        {
            foreach (var key in keys)
            {
                if (obj.TryGetProperty(key, out var prop) && prop.ValueKind == JsonValueKind.String)
                {
                    string s = prop.GetString() ?? "";
                    if (!string.IsNullOrWhiteSpace(s)) return s;
                }
            }
            return "";
        }

        private static string ExtractArtists(JsonElement obj)
        {
            if (obj.TryGetProperty("artists", out var arEl) && arEl.ValueKind == JsonValueKind.Array)
            {
                var names = new List<string>();
                foreach (var item in arEl.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String)
                    {
                        string s = item.GetString() ?? "";
                        if (s.Length > 0) names.Add(s);
                    }
                    else if (item.ValueKind == JsonValueKind.Object)
                    {
                        string s = TryGetFirstString(item, "name", "artist_name");
                        if (s.Length > 0) names.Add(s);
                    }
                }
                if (names.Count > 0) return string.Join(", ", names);
            }
            return TryGetFirstString(obj, "artist", "artist_name");
        }

        public static List<LyricLine> ParseLyricJson(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var lines = FindStartMsLineArray(doc.RootElement);
                if (lines.Count > 0) return lines;

                string? lrc = FindLrcString(doc.RootElement);
                if (!string.IsNullOrEmpty(lrc))
                    return LyricsProviderBase.ParseLrc(lrc);
            }
            catch { }
            return new List<LyricLine>();
        }

        private static List<LyricLine> FindStartMsLineArray(JsonElement el)
        {
            if (el.ValueKind == JsonValueKind.Array)
            {
                if (el.GetArrayLength() > 0 && el.EnumerateArray().All(e => e.ValueKind == JsonValueKind.Object && e.TryGetProperty("startMs", out _)))
                {
                    var lines = new List<LyricLine>();
                    foreach (var item in el.EnumerateArray())
                    {
                        long startMs = ReadLong(item.GetProperty("startMs"));
                        string text = TryGetFirstString(item, "text", "content", "lyric");
                        var line = new LyricLine { TimeMs = startMs, Text = text };

                        if (item.TryGetProperty("words", out var wArr) && wArr.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var w in wArr.EnumerateArray())
                            {
                                if (w.ValueKind != JsonValueKind.Object) continue;
                                long ws = w.TryGetProperty("startMs", out var wsEl) ? ReadLong(wsEl) : startMs;
                                long we = w.TryGetProperty("endMs", out var weEl) ? ReadLong(weEl) : ws + 20;
                                string wt = TryGetFirstString(w, "text", "word", "content");
                                if (wt.Length > 0)
                                    line.Words.Add(new LyricWord { StartMs = ws, EndMs = Math.Max(ws + 20, we), Text = wt });
                            }
                        }

                        if (line.Words.Count > 0 && string.IsNullOrEmpty(line.Text))
                            line.Text = string.Concat(line.Words.Select(w => w.Text));

                        if (!string.IsNullOrWhiteSpace(line.Text) || line.Words.Count > 0)
                            lines.Add(line);
                    }
                    if (lines.Count > 0) return lines;
                }

                foreach (var item in el.EnumerateArray())
                {
                    var found = FindStartMsLineArray(item);
                    if (found.Count > 0) return found;
                }
            }
            else if (el.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in el.EnumerateObject())
                {
                    var found = FindStartMsLineArray(prop.Value);
                    if (found.Count > 0) return found;
                }
            }

            return new List<LyricLine>();
        }

        private static string? FindLrcString(JsonElement el)
        {
            if (el.ValueKind == JsonValueKind.String)
            {
                string s = el.GetString() ?? "";
                if (s.Contains('[') && s.Contains(':'))
                    return s;
            }
            else if (el.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in el.EnumerateObject())
                {
                    var found = FindLrcString(prop.Value);
                    if (found != null) return found;
                }
            }
            else if (el.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in el.EnumerateArray())
                {
                    var found = FindLrcString(item);
                    if (found != null) return found;
                }
            }
            return null;
        }

        private static long ReadLong(JsonElement el)
        {
            if (el.ValueKind == JsonValueKind.Number)
            {
                if (el.TryGetInt64(out long l)) return l;
                if (el.TryGetDouble(out double d)) return (long)Math.Round(d);
            }
            if (el.ValueKind == JsonValueKind.String && long.TryParse(el.GetString(), out long parsed))
                return parsed;
            return 0;
        }

        public async Task<bool> ProbeAsync()
        {
            try
            {
                if (!await PingHealthAsync(BaseUrl)) return false;
                var tracks = await SearchAsync("晴天");
                return tracks.Count > 0;
            }
            catch
            {
                return false;
            }
        }

        public void Dispose()
        {
            try
            {
                if (_managedProcess != null && !_managedProcess.HasExited)
                    _managedProcess.Kill(entireProcessTree: true);
            }
            catch { }
            _managedProcess?.Dispose();
            _managedProcess = null;
            _http.Dispose();
        }
    }
}
