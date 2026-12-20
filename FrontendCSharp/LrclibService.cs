using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace SpotifyLyricsIsland
{
    public class LyricLine
    {
        public long TimeMs { get; set; }
        public string Text { get; set; } = string.Empty;
    }

    public class LyricsResult
    {
        public bool IsSynced { get; set; }
        public List<LyricLine> Lines { get; set; } = new();
    }

    public class LrclibService
    {
        private readonly HttpClient _http;
        private readonly string _cacheDir;

        public LrclibService()
        {
            _http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("SpotifyLyricsIsland/1.0.0");
            _cacheDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SpotifyLyricsIsland", "cache");
            Directory.CreateDirectory(_cacheDir);
        }

        public async Task<LyricsResult> GetLyricsAsync(string title, string artist, string album, long durationMs)
        {
            if (string.IsNullOrWhiteSpace(title))
                return new LyricsResult();

            string safeKey = SanitizeFileName($"{artist}_{title}");
            string cacheFile = Path.Combine(_cacheDir, safeKey + ".json");

            if (File.Exists(cacheFile))
            {
                try
                {
                    string cachedJson = await File.ReadAllTextAsync(cacheFile);
                    var parsed = ParseLrclibJson(cachedJson);
                    if (parsed.Lines.Count > 0) return parsed;
                }
                catch { }
            }

            try
            {
                int durationSec = (int)(durationMs / 1000);
                string url = $"https://lrclib.net/api/get?track_name={Uri.EscapeDataString(title)}&artist_name={Uri.EscapeDataString(artist)}";
                if (!string.IsNullOrWhiteSpace(album))
                    url += $"&album_name={Uri.EscapeDataString(album)}";
                if (durationSec > 0)
                    url += $"&duration={durationSec}";

                var resp = await _http.GetAsync(url);
                if (resp.IsSuccessStatusCode)
                {
                    string json = await resp.Content.ReadAsStringAsync();
                    await File.WriteAllTextAsync(cacheFile, json);
                    var res = ParseLrclibJson(json);
                    if (res.Lines.Count > 0) return res;
                }
            }
            catch { }

            try
            {
                string q = Uri.EscapeDataString($"{title} {artist}".Trim());
                string searchUrl = $"https://lrclib.net/api/search?q={q}";
                var resp = await _http.GetAsync(searchUrl);
                if (resp.IsSuccessStatusCode)
                {
                    string jsonArray = await resp.Content.ReadAsStringAsync();
                    using var doc = JsonDocument.Parse(jsonArray);
                    if (doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0)
                    {
                        JsonElement best = doc.RootElement[0];
                        foreach (var item in doc.RootElement.EnumerateArray())
                        {
                            if (item.TryGetProperty("syncedLyrics", out var sl) && sl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(sl.GetString()))
                            {
                                best = item;
                                break;
                            }
                        }
                        string bestJson = best.GetRawText();
                        await File.WriteAllTextAsync(cacheFile, bestJson);
                        var res = ParseLrclibJson(bestJson);
                        if (res.Lines.Count > 0) return res;
                    }
                }
            }
            catch { }

            return new LyricsResult();
        }

        private LyricsResult ParseLrclibJson(string json)
        {
            var result = new LyricsResult();
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (root.TryGetProperty("syncedLyrics", out var syncedProp) &&
                syncedProp.ValueKind == JsonValueKind.String)
            {
                string? lrc = syncedProp.GetString();
                if (!string.IsNullOrWhiteSpace(lrc))
                {
                    result.IsSynced = true;
                    result.Lines = ParseLrc(lrc);
                    if (result.Lines.Count > 0) return result;
                }
            }

            if (root.TryGetProperty("plainLyrics", out var plainProp) &&
                plainProp.ValueKind == JsonValueKind.String)
            {
                string? plain = plainProp.GetString();
                if (!string.IsNullOrWhiteSpace(plain))
                {
                    result.IsSynced = false;
                    result.Lines = plain.Split('\n')
                        .Select(l => l.Trim())
                        .Where(l => !string.IsNullOrEmpty(l))
                        .Select((text, idx) => new LyricLine { TimeMs = idx * 3000L, Text = text })
                        .ToList();
                }
            }

            return result;
        }

        private static readonly Regex LrcRegex = new(@"\[(\d{1,2}):(\d{2})(?:\.(\d{1,3}))?\]", RegexOptions.Compiled);

        private List<LyricLine> ParseLrc(string lrcContent)
        {
            var list = new List<LyricLine>();
            var rawLines = lrcContent.Split('\n');

            foreach (var raw in rawLines)
            {
                var matches = LrcRegex.Matches(raw);
                if (matches.Count == 0) continue;

                string text = LrcRegex.Replace(raw, "").Trim();
                if (string.IsNullOrEmpty(text)) text = "♪";

                foreach (Match m in matches)
                {
                    int min = int.Parse(m.Groups[1].Value);
                    int sec = int.Parse(m.Groups[2].Value);
                    int ms = 0;
                    if (m.Groups[3].Success)
                    {
                        string frac = m.Groups[3].Value.PadRight(3, '0');
                        if (frac.Length > 3) frac = frac.Substring(0, 3);
                        ms = int.Parse(frac);
                    }
                    long totalMs = (min * 60L + sec) * 1000L + ms;
                    list.Add(new LyricLine { TimeMs = totalMs, Text = text });
                }
            }

            return list.OrderBy(x => x.TimeMs).ToList();
        }

        private static string SanitizeFileName(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            return name.Length > 100 ? name.Substring(0, 100) : name;
        }
    }
}
