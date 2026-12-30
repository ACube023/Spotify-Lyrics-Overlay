using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace SpotifyLyricsIsland
{
    public class LyricWord
    {
        public long StartMs { get; set; }
        public long EndMs { get; set; }
        public string Text { get; set; } = string.Empty;
    }

    public class LyricLine
    {
        public long TimeMs { get; set; }
        public string Text { get; set; } = string.Empty;
        public List<LyricWord> Words { get; set; } = new();
        public bool IsWordSynced => Words.Count > 0;
    }

    public class LyricsResult
    {
        public bool IsSynced { get; set; }
        public List<LyricLine> Lines { get; set; } = new();
        public string Source { get; set; } = string.Empty;
        public bool HasWordTiming => Lines.Exists(l => l.IsWordSynced);
    }

    public class LrclibService
    {
        private readonly HttpClient _http;
        private readonly string _cacheDir;

        private const uint LcMapSimplifiedChinese = 0x02000000;
        private const uint LcMapTraditionalChinese = 0x04000000;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int LCMapStringEx(
            string lpLocaleName,
            uint dwMapFlags,
            string lpSrcStr,
            int cchSrc,
            [Out] char[]? lpDestStr,
            int cchDest,
            IntPtr lpVersionInformation,
            IntPtr lpReserved,
            IntPtr sortHandle);

        public LrclibService()
        {
            var handler = new SocketsHttpHandler
            {
                AutomaticDecompression = DecompressionMethods.All,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5)
            };
            _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12) };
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

            title = title.Trim();
            artist = (artist ?? string.Empty).Trim();
            album = (album ?? string.Empty).Trim();
            int durationSec = durationMs > 0 ? (int)Math.Round(durationMs / 1000.0) : 0;

            string safeKey = SanitizeFileName($"{artist}_{title}");
            string cacheFile = Path.Combine(_cacheDir, safeKey + ".json");

            LyricsResult plainFallback = new();

            // 1. 快取檢查：若是同步歌詞直接回傳；若只有純文字則保留為備援並繼續尋找同步歌詞
            if (File.Exists(cacheFile))
            {
                try
                {
                    string cachedJson = await File.ReadAllTextAsync(cacheFile);
                    var parsed = ParseLrclibJson(cachedJson);
                    if (parsed.Lines.Count > 0)
                    {
                        if (parsed.IsSynced)
                            return parsed;
                        plainFallback = parsed;
                    }
                }
                catch { }
            }

            // 2. 先嘗試精準 /api/get（僅在取得「同步歌詞」時立刻返回）
            try
            {
                string url = $"https://lrclib.net/api/get?track_name={Uri.EscapeDataString(title)}&artist_name={Uri.EscapeDataString(artist)}";
                if (!string.IsNullOrWhiteSpace(album))
                    url += $"&album_name={Uri.EscapeDataString(album)}";
                if (durationSec > 0)
                    url += $"&duration={durationSec}";

                using var resp = await _http.GetAsync(url);
                if (resp.IsSuccessStatusCode)
                {
                    string json = await resp.Content.ReadAsStringAsync();
                    var res = ParseLrclibJson(json);
                    if (res.Lines.Count > 0)
                    {
                        if (res.IsSynced)
                        {
                            await TryWriteCacheAsync(cacheFile, json);
                            return res;
                        }
                        if (plainFallback.Lines.Count == 0)
                            plainFallback = res;
                    }
                }
            }
            catch { }

            // 3. 建立繁中 / 簡中 / 去除後綴的多組查詢變體
            var variants = BuildSearchVariants(title, artist);
            var candidatesByKey = new Dictionary<string, (string RawJson, LyricsResult Parsed, int Score)>(StringComparer.Ordinal);

            // 3a. 結構化搜尋 track_name + artist_name（最準確，繁簡都會試）
            foreach (var (t, a) in variants)
            {
                if (string.IsNullOrWhiteSpace(a)) continue;
                string url = $"https://lrclib.net/api/search?track_name={Uri.EscapeDataString(t)}&artist_name={Uri.EscapeDataString(a)}";
                await FetchAndCollectCandidatesAsync(url, title, artist, durationSec, candidatesByKey);
                if (HasHighConfidenceSynced(candidatesByKey))
                    break;
            }

            // 3b. 全文搜尋 q = title artist
            if (!HasHighConfidenceSynced(candidatesByKey))
            {
                foreach (var (t, a) in variants)
                {
                    string q = $"{t} {a}".Trim();
                    string url = $"https://lrclib.net/api/search?q={Uri.EscapeDataString(q)}";
                    await FetchAndCollectCandidatesAsync(url, title, artist, durationSec, candidatesByKey);
                    if (HasHighConfidenceSynced(candidatesByKey))
                        break;
                }
            }

            // 3c. 若仍找不到高信心同步歌詞，改用單獨歌名搜尋 q = title（處理歌手英文別名如 Joker Xue vs 薛之谦、或簡繁混用）
            if (!HasHighConfidenceSynced(candidatesByKey))
            {
                var seenTitles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var (t, _) in variants)
                {
                    if (!seenTitles.Add(t)) continue;
                    string url = $"https://lrclib.net/api/search?q={Uri.EscapeDataString(t)}";
                    await FetchAndCollectCandidatesAsync(url, title, artist, durationSec, candidatesByKey);
                    if (HasHighConfidenceSynced(candidatesByKey))
                        break;
                }
            }

            // 4. 選出最高分的同步歌詞；若完全沒有同步歌詞再退回純文字
            if (candidatesByKey.Count > 0)
            {
                var bestSynced = candidatesByKey.Values
                    .Where(c => c.Parsed.IsSynced && c.Parsed.Lines.Count > 0)
                    .OrderByDescending(c => c.Score)
                    .FirstOrDefault();

                if (bestSynced.Parsed != null && bestSynced.Parsed.Lines.Count > 0)
                {
                    await TryWriteCacheAsync(cacheFile, bestSynced.RawJson);
                    return bestSynced.Parsed;
                }

                var bestPlain = candidatesByKey.Values
                    .Where(c => c.Parsed.Lines.Count > 0)
                    .OrderByDescending(c => c.Score)
                    .FirstOrDefault();

                if (bestPlain.Parsed != null && bestPlain.Parsed.Lines.Count > 0)
                {
                    if (plainFallback.Lines.Count == 0)
                    {
                        await TryWriteCacheAsync(cacheFile, bestPlain.RawJson);
                        return bestPlain.Parsed;
                    }
                }
            }

            return plainFallback;
        }

        private static bool HasHighConfidenceSynced(Dictionary<string, (string RawJson, LyricsResult Parsed, int Score)> candidates)
        {
            return candidates.Values.Any(c => c.Parsed.IsSynced && c.Parsed.Lines.Count >= 3 && c.Score >= 140);
        }

        private async Task FetchAndCollectCandidatesAsync(
            string searchUrl,
            string origTitle,
            string origArtist,
            int durationSec,
            Dictionary<string, (string RawJson, LyricsResult Parsed, int Score)> candidatesByKey)
        {
            try
            {
                using var resp = await _http.GetAsync(searchUrl);
                if (!resp.IsSuccessStatusCode) return;

                string jsonArray = await resp.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(jsonArray);
                if (doc.RootElement.ValueKind != JsonValueKind.Array) return;

                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    string key = item.TryGetProperty("id", out var idProp)
                        ? idProp.ToString()
                        : item.GetRawText().GetHashCode().ToString();

                    if (candidatesByKey.ContainsKey(key)) continue;

                    string raw = item.GetRawText();
                    var parsed = ParseLrclibJson(raw);
                    if (parsed.Lines.Count == 0) continue;

                    int score = ScoreCandidate(item, parsed, origTitle, origArtist, durationSec);
                    if (score <= 0) continue;

                    candidatesByKey[key] = (raw, parsed, score);
                }
            }
            catch { }
        }

        private static int ScoreCandidate(
            JsonElement item,
            LyricsResult parsed,
            string origTitle,
            string origArtist,
            int targetDurationSec)
        {
            string gotTitle = item.TryGetProperty("trackName", out var tn) && tn.ValueKind == JsonValueKind.String
                ? tn.GetString() ?? ""
                : "";
            string gotArtist = item.TryGetProperty("artistName", out var an) && an.ValueKind == JsonValueKind.String
                ? an.GetString() ?? ""
                : "";
            double gotDuration = 0;
            if (item.TryGetProperty("duration", out var durProp) && durProp.ValueKind == JsonValueKind.Number)
                gotDuration = durProp.GetDouble();

            var titleNorms = GetNormalizedScriptSet(origTitle);
            var gotTitleNorms = GetNormalizedScriptSet(gotTitle);
            var artistNorms = GetNormalizedScriptSet(origArtist);
            var gotArtistNorms = GetNormalizedScriptSet(gotArtist);

            int titleScore = 0;
            if (titleNorms.Overlaps(gotTitleNorms))
            {
                titleScore = 50;
            }
            else if (titleNorms.Any(t => t.Length > 0 && gotTitleNorms.Any(g => g.Contains(t) || t.Contains(g))))
            {
                titleScore = 25;
            }

            // 歌名完全不相符的結果直接排除，避免單曲名搜尋撈到無關歌曲
            if (titleScore == 0 && !string.IsNullOrWhiteSpace(origTitle))
                return -1;

            int score = titleScore;

            if (!string.IsNullOrWhiteSpace(origArtist))
            {
                if (artistNorms.Overlaps(gotArtistNorms))
                {
                    score += 35;
                }
                else if (artistNorms.Any(a => a.Length > 0 && gotArtistNorms.Any(g => g.Contains(a) || a.Contains(g))))
                {
                    score += 18;
                }
            }

            if (targetDurationSec > 0 && gotDuration > 0)
            {
                double diff = Math.Abs(gotDuration - targetDurationSec);
                if (diff <= 2.5) score += 40;
                else if (diff <= 6.0) score += 30;
                else if (diff <= 12.0) score += 18;
                else if (diff <= 20.0) score += 5;
                else if (diff > 30.0) score -= 35;
            }

            if (parsed.IsSynced)
            {
                score += parsed.Lines.Count >= 3 ? 60 : 15;
            }

            return score;
        }

        private static List<(string Title, string Artist)> BuildSearchVariants(string title, string artist)
        {
            var result = new List<(string Title, string Artist)>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void Add(string t, string a)
            {
                t = (t ?? "").Trim();
                a = (a ?? "").Trim();
                if (string.IsNullOrEmpty(t)) return;
                string key = $"{t}\u001F{a}";
                if (seen.Add(key))
                    result.Add((t, a));
            }

            string cleanTitle = StripTitleSuffix(title);
            string primaryArtist = ExtractPrimaryArtist(artist);

            // 原始、簡體、繁體
            Add(title, artist);
            Add(ToSimplified(title), ToSimplified(artist));
            Add(ToTraditional(title), ToTraditional(artist));

            // 去除括號或副標題後綴的版本（如 " - 電影《...》主題曲"）
            if (!string.Equals(cleanTitle, title, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(cleanTitle))
            {
                Add(cleanTitle, artist);
                Add(ToSimplified(cleanTitle), ToSimplified(artist));
                Add(ToTraditional(cleanTitle), ToTraditional(artist));
            }

            // 多歌手時補上第一位歌手版本
            if (!string.Equals(primaryArtist, artist, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(primaryArtist))
            {
                Add(cleanTitle, primaryArtist);
                Add(ToSimplified(cleanTitle), ToSimplified(primaryArtist));
                Add(ToTraditional(cleanTitle), ToTraditional(primaryArtist));
            }

            return result;
        }

        private static HashSet<string> GetNormalizedScriptSet(string text)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(text)) return set;

            string orig = NormalizeMeta(text);
            string simp = NormalizeMeta(ToSimplified(text));
            string trad = NormalizeMeta(ToTraditional(text));

            if (orig.Length > 0) set.Add(orig);
            if (simp.Length > 0) set.Add(simp);
            if (trad.Length > 0) set.Add(trad);

            string clean = StripTitleSuffix(text);
            if (!string.Equals(clean, text, StringComparison.Ordinal))
            {
                string cOrig = NormalizeMeta(clean);
                string cSimp = NormalizeMeta(ToSimplified(clean));
                string cTrad = NormalizeMeta(ToTraditional(clean));
                if (cOrig.Length > 0) set.Add(cOrig);
                if (cSimp.Length > 0) set.Add(cSimp);
                if (cTrad.Length > 0) set.Add(cTrad);
            }

            return set;
        }

        private static readonly Regex SuffixRegex = new(@"\s*([\-–—]\s+.*|[\(（\[【][^\)）\]】]*[\)）\]】])$", RegexOptions.Compiled);
        private static readonly Regex ArtistSplitRegex = new(@"\s*(?:,|/|&|feat\.?|ft\.?|×|、)\s*", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex NonWordRegex = new(@"[\s\p{P}\p{S}]+", RegexOptions.Compiled);

        private static string StripTitleSuffix(string title)
        {
            if (string.IsNullOrWhiteSpace(title)) return string.Empty;
            string s = title.Trim();
            for (int i = 0; i < 2; i++)
            {
                string next = SuffixRegex.Replace(s, "").Trim();
                if (string.IsNullOrEmpty(next) || next == s) break;
                s = next;
            }
            return s;
        }

        private static string ExtractPrimaryArtist(string artist)
        {
            if (string.IsNullOrWhiteSpace(artist)) return string.Empty;
            var parts = ArtistSplitRegex.Split(artist.Trim());
            return parts.Length > 0 ? parts[0].Trim() : artist.Trim();
        }

        private static string NormalizeMeta(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            return NonWordRegex.Replace(text.Trim().ToLowerInvariant(), "");
        }

        public static string ToSimplified(string text) => ConvertChinese(text, LcMapSimplifiedChinese);
        public static string ToTraditional(string text) => ConvertChinese(text, LcMapTraditionalChinese);

        private static string ConvertChinese(string text, uint flag)
        {
            if (string.IsNullOrEmpty(text)) return text;
            try
            {
                int needed = LCMapStringEx("zh-CN", flag, text, text.Length, null, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                if (needed <= 0) return text;
                char[] buf = new char[needed];
                int written = LCMapStringEx("zh-CN", flag, text, text.Length, buf, buf.Length, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                return written > 0 ? new string(buf, 0, written) : text;
            }
            catch
            {
                return text;
            }
        }

        private static async Task TryWriteCacheAsync(string cacheFile, string json)
        {
            try
            {
                await File.WriteAllTextAsync(cacheFile, json);
            }
            catch { }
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

        private static readonly Regex LrcRegex = new(@"\[\s*(\d{1,3}):(\d{2})(?:[.:](\d{1,3}))?\s*\]", RegexOptions.Compiled);
        private static readonly Regex LrcWordTag = new(@"<(\d{1,3}):(\d{2})[.:](\d{1,3})>", RegexOptions.Compiled);

        private static long ParseTagMs(Match m)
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
            return (min * 60L + sec) * 1000L + ms;
        }

        public static List<LyricLine> ParseLrc(string lrcContent)
        {
            var list = new List<LyricLine>();
            var rawLines = lrcContent.Split('\n');

            foreach (var raw in rawLines)
            {
                var matches = LrcRegex.Matches(raw);
                if (matches.Count == 0) continue;

                string body = LrcRegex.Replace(raw, "").Trim();
                var wordMatches = LrcWordTag.Matches(body);

                if (wordMatches.Count > 0)
                {
                    var words = new List<LyricWord>();
                    var sb = new System.Text.StringBuilder();

                    for (int i = 0; i < wordMatches.Count; i++)
                    {
                        var wm = wordMatches[i];
                        long wStart = ParseTagMs(wm);
                        int txtStart = wm.Index + wm.Length;
                        int txtEnd = (i + 1 < wordMatches.Count) ? wordMatches[i + 1].Index : body.Length;
                        string wText = body.Substring(txtStart, txtEnd - txtStart);
                        long wEnd = (i + 1 < wordMatches.Count)
                            ? ParseTagMs(wordMatches[i + 1])
                            : wStart + Math.Max(200L, wText.Length * 120L);

                        if (wText.Length > 0)
                        {
                            words.Add(new LyricWord
                            {
                                StartMs = wStart,
                                EndMs = Math.Max(wStart + 20L, wEnd),
                                Text = wText
                            });
                            sb.Append(wText);
                        }
                    }

                    string cleanText = sb.ToString().Trim();
                    if (string.IsNullOrEmpty(cleanText)) cleanText = "♪";

                    foreach (Match m in matches)
                    {
                        long totalMs = ParseTagMs(m);
                        list.Add(new LyricLine
                        {
                            TimeMs = totalMs,
                            Text = cleanText,
                            Words = words.Count > 0 ? new List<LyricWord>(words) : new List<LyricWord>()
                        });
                    }
                }
                else
                {
                    string text = body;
                    if (string.IsNullOrEmpty(text)) text = "♪";

                    foreach (Match m in matches)
                    {
                        long totalMs = ParseTagMs(m);
                        list.Add(new LyricLine { TimeMs = totalMs, Text = text });
                    }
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
