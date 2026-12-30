using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace SpotifyLyricsIsland
{
    public abstract class LyricsProviderBase : ILyricsProvider
    {
        protected static readonly HttpClient SharedHttp = CreateSharedHttpClient();
        private static readonly SemaphoreSlim ConcurrencyGate = new(1, 1);

        private static readonly Regex MetaCleanRegex = new(
            @"\s*([\-–—]\s+.*|[\(（\[【][^\)）\]】]*[\)）\]】])$",
            RegexOptions.Compiled);

        private static readonly Regex ArtistSplitRegex = new(
            @"\s*(?:,|/|&|feat\.?|ft\.?|×|、)\s*",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex NonWordRegex = new(
            @"[\s\p{P}\p{S}]+",
            RegexOptions.Compiled);

        private static readonly Regex InlineTagStripRegex = new(
            @"<[^>]*>|\[\s*(?:ti|ar|al|by|offset|hash|sign|qq|total|id|re|ve|au|la|length)\s*:[^\]]*\]",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex MultiSpaceRegex = new(@"\s{2,}", RegexOptions.Compiled);

        private static readonly Regex CreditLineRegex = new(
            @"^(?:作?\s*[詞词曲編编監监製制唱演和錄录混母吉貝贝鼓弦管鋼钢鍵键策統统企宣發行行鳴鸣謝谢翻校對对]|[Pp]roduced|[Ww]ritten|[Cc]omposed|[Ll]yrics?|[Mm]usic|[Aa]rranged|[Mm]ixed|[Mm]astered|[Rr]ecorded|[Vv]ocals?|[Bb]y|OP|SP|ISRC|TME|KUGOU|QQ)\s*[:：\-—/]",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex DisclaimerLineRegex = new(
            @"(?:未[經经][許许]可|不得翻[唱錄录]|版[權权](?:所有|歸归|[聲声]明)|本歌[詞词]由|NOT\s+for\s+Commercial|All\s+Rights\s+Reserved|Copyright|\*{3,}|[©℗]|QQ\s*音[樂乐]|[網网]易[雲云]音[樂乐]|酷狗音[樂乐]|汽水音[樂乐]|Musixmatch|[純纯]音[樂乐][，,\s]*[請请]欣[賞赏]|文[檔档]由|由.{0,12}(?:提供|製作|制作|翻譯|翻译|上傳|上传))",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static string CleanLyricText(string? text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            string s = text
                .Replace("&apos;", "'")
                .Replace("&quot;", "\"")
                .Replace("&amp;", "&")
                .Replace("&lt;", "<")
                .Replace("&gt;", ">")
                .Replace("\u200b", "")
                .Replace("\ufeff", "");
            s = InlineTagStripRegex.Replace(s, "");
            s = MultiSpaceRegex.Replace(s, " ");
            return s.Trim();
        }

        public static bool IsJunkLine(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return true;
            string t = text.Trim();
            if (t.Length == 0) return true;
            if (t == "♪" || t == "♫" || t == "-" || t == "—") return false;
            if (DisclaimerLineRegex.IsMatch(t)) return true;
            if (CreditLineRegex.IsMatch(t)) return true;
            // 常見「詞：XXX / 曲：XXX」或純製作者分隔行
            if (Regex.IsMatch(t, @"^(?:作[詞词]|作[曲]|編[曲编]|[詞词]\s*[:：]|[曲]\s*[:：]|演唱\s*[:：]|歌手\s*[:：]|原唱\s*[:：]|歌[詞词]\s*[:：])"))
                return true;
            return false;
        }

        private static readonly JsonSerializerOptions CacheJsonOptions = new()
        {
            WriteIndented = false
        };

        public abstract string Name { get; }
        protected abstract string CachePrefix { get; }

        private static HttpClient CreateSharedHttpClient()
        {
            var handler = new SocketsHttpHandler
            {
                AutomaticDecompression = DecompressionMethods.All,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5)
            };
            var client = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(12)
            };
            client.DefaultRequestHeaders.UserAgent.ParseAdd(
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
            return client;
        }

        public async Task<LyricsResult> GetLyricsAsync(string title, string artist, string album, long durationMs)
        {
            if (string.IsNullOrWhiteSpace(title))
                return new LyricsResult { Source = Name };

            title = title.Trim();
            artist = (artist ?? string.Empty).Trim();
            album = (album ?? string.Empty).Trim();

            string cachePath = GetCacheFilePath(title, artist, durationMs);
            var cached = await TryReadCacheAsync(cachePath);
            if (cached != null && cached.Lines.Count > 0)
            {
                cached.Source = Name;
                return cached;
            }

            await ConcurrencyGate.WaitAsync();
            try
            {
                var result = await FetchInternalAsync(title, artist, album, durationMs);
                result.Source = Name;
                if (result.Lines.Count > 0)
                {
                    Normalize(result, durationMs);
                    await TryWriteCacheAsync(cachePath, result);
                }
                return result;
            }
            catch (Exception ex)
            {
                LogUnexpectedResponse("(exception)", 0, ex.ToString());
                return new LyricsResult { Source = Name };
            }
            finally
            {
                ConcurrencyGate.Release();
            }
        }

        protected abstract Task<LyricsResult> FetchInternalAsync(string title, string artist, string album, long durationMs);

        private string GetCacheFilePath(string title, string artist, long durationMs)
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SpotifyLyricsIsland", "cache", "providers");
            Directory.CreateDirectory(dir);

            string rawKey = $"v2|{CachePrefix}|{Clean(title)}|{Clean(PrimaryArtist(artist))}|{durationMs / 1000}";
            byte[] hash = SHA1.HashData(Encoding.UTF8.GetBytes(rawKey));
            string hex = Convert.ToHexString(hash).ToLowerInvariant()[..16];
            return Path.Combine(dir, $"{CachePrefix}_{hex}.json");
        }

        private static async Task<LyricsResult?> TryReadCacheAsync(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                string json = await File.ReadAllTextAsync(path);
                return JsonSerializer.Deserialize<LyricsResult>(json, CacheJsonOptions);
            }
            catch
            {
                return null;
            }
        }

        private static async Task TryWriteCacheAsync(string path, LyricsResult result)
        {
            try
            {
                string json = JsonSerializer.Serialize(result, CacheJsonOptions);
                await File.WriteAllTextAsync(path, json);
            }
            catch { }
        }

        protected void LogUnexpectedResponse(string url, int statusCode, string body)
        {
            try
            {
                string logDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs");
                Directory.CreateDirectory(logDir);
                string file = Path.Combine(logDir, $"lyrics-{CachePrefix}.log");
                string snippet = body.Length > 2048 ? body[..2048] : body;
                string entry = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] URL={url} Status={statusCode}\n{snippet}\n\n";
                File.AppendAllText(file, entry, Encoding.UTF8);
            }
            catch { }
        }

        public static string Clean(string? input)
        {
            if (string.IsNullOrWhiteSpace(input)) return string.Empty;
            string s = input.Trim();
            for (int i = 0; i < 2; i++)
            {
                string next = MetaCleanRegex.Replace(s, "").Trim();
                if (string.IsNullOrEmpty(next) || next == s) break;
                s = next;
            }
            return s;
        }

        public static string PrimaryArtist(string? artist)
        {
            if (string.IsNullOrWhiteSpace(artist)) return string.Empty;
            var parts = ArtistSplitRegex.Split(artist.Trim());
            return parts.Length > 0 ? parts[0].Trim() : artist.Trim();
        }

        private static string NormalizeMeta(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return string.Empty;
            return NonWordRegex.Replace(s.Trim().ToLowerInvariant(), "");
        }

        private static HashSet<string> BuildScriptVariants(string? raw)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(raw)) return set;

            void Add(string v)
            {
                string n = NormalizeMeta(v);
                if (n.Length > 0) set.Add(n);
            }

            Add(raw);
            Add(LrclibService.ToSimplified(raw));
            Add(LrclibService.ToTraditional(raw));

            string cleaned = Clean(raw);
            if (!string.Equals(cleaned, raw, StringComparison.Ordinal))
            {
                Add(cleaned);
                Add(LrclibService.ToSimplified(cleaned));
                Add(LrclibService.ToTraditional(cleaned));
            }
            return set;
        }

        private static readonly Regex VariantKeywordRegex = new(
            @"(?:\b(?:live|dj|remix|cover|instrumental|karaoke|ktv|acoustic|sped\s*up|speed\s*up|slowed|reverb|demo|edit)\b|翻唱|伴奏|純音樂|纯音乐|現場|现场|演唱會|演唱会|戲腔|版)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>
        /// 嚴格校驗標題、歌手、版本關鍵字與歌曲長度：
        /// 標題完全相同 +45 / 長度比例 ≥0.55 之包含 +24 / 其他 -1（直接淘汰）；
        /// 歌手相同 +35 / 部分重疊 +18 / 明確不符 -30（阻擋翻唱或同名不同人）；
        /// 目標無 Live/DJ/伴奏/翻唱 等字樣但候選有 -25；
        /// 時長差 ≤1.5s +25、≤4s +18、≤8s +8、≤12s 0、>12s -25、>25s -45。門檻 60 分。
        /// </summary>
        public static int Score(
            string targetTitle, string targetArtist, long targetDurMs,
            string gotTitle, string gotArtist, long gotDurMs)
        {
            var tSet = BuildScriptVariants(targetTitle);
            var gtSet = BuildScriptVariants(gotTitle);

            int titleScore;
            if (tSet.Count == 0 || gtSet.Count == 0)
            {
                return -1;
            }
            else if (tSet.Overlaps(gtSet))
            {
                titleScore = 45;
            }
            else
            {
                bool goodContain = tSet.Any(t => gtSet.Any(g =>
                {
                    if (!g.Contains(t) && !t.Contains(g)) return false;
                    int minLen = Math.Min(t.Length, g.Length);
                    int maxLen = Math.Max(t.Length, g.Length);
                    return maxLen > 0 && (double)minLen / maxLen >= 0.55;
                }));
                if (!goodContain) return -1;
                titleScore = 24;
            }

            int score = titleScore;

            // 歌手嚴格校驗：明確不符扣 30 分，避免「愛在西元前 周杰倫」匹配到同名或翻唱曲
            if (!string.IsNullOrWhiteSpace(targetArtist) && !string.IsNullOrWhiteSpace(gotArtist))
            {
                var aSet = BuildScriptVariants(targetArtist);
                var paSet = BuildScriptVariants(PrimaryArtist(targetArtist));
                var gaSet = BuildScriptVariants(gotArtist);
                aSet.UnionWith(paSet);

                // 也把候選者的多位歌手拆開比對（例如 "周杰倫, XXX"）
                foreach (var part in ArtistSplitRegex.Split(gotArtist))
                {
                    if (!string.IsNullOrWhiteSpace(part))
                        gaSet.UnionWith(BuildScriptVariants(part));
                }

                if (aSet.Overlaps(gaSet))
                {
                    score += 35;
                }
                else if (aSet.Any(a => gaSet.Any(g =>
                {
                    if (a.Length < 2 || g.Length < 2) return false;
                    if (!g.Contains(a) && !a.Contains(g)) return false;
                    int minLen = Math.Min(a.Length, g.Length);
                    int maxLen = Math.Max(a.Length, g.Length);
                    return maxLen > 0 && (double)minLen / maxLen >= 0.5;
                })))
                {
                    score += 18;
                }
                else
                {
                    score -= 30;
                }
            }

            // 版本關鍵字差異懲罰（目標是原曲但候選是 Live / DJ / 伴奏 / 翻唱 / Remix）
            if (!string.IsNullOrWhiteSpace(gotTitle) && !VariantKeywordRegex.IsMatch(targetTitle ?? ""))
            {
                if (VariantKeywordRegex.IsMatch(gotTitle))
                    score -= 25;
            }

            // 歌曲長度嚴格校驗
            if (targetDurMs > 0 && gotDurMs > 0)
            {
                double diffSec = Math.Abs(targetDurMs - gotDurMs) / 1000.0;
                if (diffSec <= 1.5) score += 25;
                else if (diffSec <= 4.0) score += 18;
                else if (diffSec <= 8.0) score += 8;
                else if (diffSec <= 12.0) score += 0;
                else if (diffSec <= 25.0) score -= 25;
                else score -= 45;
            }

            return score;
        }

        public static List<LyricLine> ParseLrc(string lrcContent) => LrclibService.ParseLrc(lrcContent);

        /// <summary>
        /// 統一清洗並正規化成 LRCLIB 風格的一致格式：
        /// 移除聲明/製作名單/冗餘標記、丟空行、按 TimeMs 排序與去重、
        /// 逐字 StartMs 單調遞增且夾進行區間、單字最短 20ms、由 Words 重建 Text。
        /// </summary>
        public static void Normalize(LyricsResult result, long trackDurationMs = 0)
        {
            if (result.Lines == null)
            {
                result.Lines = new List<LyricLine>();
                return;
            }

            var cleaned = new List<LyricLine>(result.Lines.Count);
            foreach (var raw in result.Lines)
            {
                if (raw == null) continue;
                string rawText = raw.Words.Count > 0 && string.IsNullOrWhiteSpace(raw.Text)
                    ? string.Concat(raw.Words.Select(w => w.Text))
                    : raw.Text;
                string text = CleanLyricText(rawText);
                if (IsJunkLine(text)) continue;

                raw.Text = text;
                cleaned.Add(raw);
            }

            cleaned = cleaned
                .OrderBy(l => l.TimeMs)
                .ToList();

            // 去除同一時間且文字完全相同的重複行
            var deduped = new List<LyricLine>(cleaned.Count);
            foreach (var line in cleaned)
            {
                if (deduped.Count > 0 &&
                    Math.Abs(deduped[^1].TimeMs - line.TimeMs) <= 30 &&
                    string.Equals(deduped[^1].Text, line.Text, StringComparison.Ordinal))
                {
                    if (!deduped[^1].IsWordSynced && line.IsWordSynced)
                        deduped[^1] = line;
                    continue;
                }
                deduped.Add(line);
            }

            result.Lines = deduped;

            for (int i = 0; i < result.Lines.Count; i++)
            {
                var line = result.Lines[i];
                long lineStart = Math.Max(0, line.TimeMs);
                line.TimeMs = lineStart;

                long nextStart = (i + 1 < result.Lines.Count)
                    ? Math.Max(lineStart + 120, result.Lines[i + 1].TimeMs)
                    : Math.Max(lineStart + 120, trackDurationMs > lineStart ? trackDurationMs : lineStart + 4000);

                if (line.Words.Count > 0)
                {
                    long cursor = lineStart;
                    var cleanWords = new List<LyricWord>(line.Words.Count);
                    for (int w = 0; w < line.Words.Count; w++)
                    {
                        var word = line.Words[w];
                        if (string.IsNullOrEmpty(word.Text)) continue;
                        string wText = word.Text
                            .Replace("&apos;", "'")
                            .Replace("&quot;", "\"")
                            .Replace("&amp;", "&");
                        if (wText.Length == 0) continue;

                        long wStart = Math.Clamp(Math.Max(cursor, word.StartMs), lineStart, Math.Max(lineStart, nextStart - 20));
                        long wEnd = Math.Max(wStart + 20, word.EndMs);
                        if (wEnd > nextStart) wEnd = Math.Max(wStart + 20, nextStart);

                        cleanWords.Add(new LyricWord
                        {
                            StartMs = wStart,
                            EndMs = wEnd,
                            Text = wText
                        });
                        cursor = wStart;
                    }

                    line.Words = cleanWords;
                    if (line.Words.Count > 0)
                    {
                        var sb = new StringBuilder();
                        foreach (var w in line.Words) sb.Append(w.Text);
                        string rebuilt = CleanLyricText(sb.ToString());
                        if (!string.IsNullOrWhiteSpace(rebuilt))
                            line.Text = rebuilt;
                    }
                }
            }

            result.Lines.RemoveAll(l => IsJunkLine(l.Text));
        }

        public static LyricsResult CloneWithScript(LyricsResult source, LyricScriptMode mode)
        {
            if (source == null) return new LyricsResult();
            if (mode == LyricScriptMode.Original) return source;

            static string Convert(string s, LyricScriptMode m) => m switch
            {
                LyricScriptMode.Traditional => LrclibService.ToTraditional(s),
                LyricScriptMode.Simplified => LrclibService.ToSimplified(s),
                _ => s
            };

            var copy = new LyricsResult
            {
                IsSynced = source.IsSynced,
                Source = source.Source,
                Lines = new List<LyricLine>(source.Lines.Count)
            };

            foreach (var line in source.Lines)
            {
                var newLine = new LyricLine
                {
                    TimeMs = line.TimeMs,
                    Text = Convert(line.Text, mode),
                    Words = new List<LyricWord>(line.Words.Count)
                };
                foreach (var w in line.Words)
                {
                    newLine.Words.Add(new LyricWord
                    {
                        StartMs = w.StartMs,
                        EndMs = w.EndMs,
                        Text = Convert(w.Text, mode)
                    });
                }
                copy.Lines.Add(newLine);
            }

            return copy;
        }

        /// <summary>
        /// 將任意來源的 LyricsResult 輸出為固定 LRCLIB / 增強型 LRC 字串格式。
        /// </summary>
        public static string ToStandardLrc(LyricsResult result, bool includeWordTags = true)
        {
            if (result.Lines == null || result.Lines.Count == 0) return string.Empty;
            var sb = new StringBuilder();
            foreach (var line in result.Lines)
            {
                if (!result.IsSynced)
                {
                    sb.AppendLine(line.Text);
                    continue;
                }

                sb.Append('[').Append(FormatLrcTime(line.TimeMs)).Append(']');
                if (includeWordTags && line.IsWordSynced)
                {
                    foreach (var w in line.Words)
                        sb.Append('<').Append(FormatLrcTime(w.StartMs)).Append('>').Append(w.Text);
                }
                else
                {
                    sb.Append(line.Text);
                }
                sb.AppendLine();
            }
            return sb.ToString().TrimEnd();
        }

        private static string FormatLrcTime(long ms)
        {
            ms = Math.Max(0, ms);
            long min = ms / 60000;
            long sec = (ms % 60000) / 1000;
            long cs = (ms % 1000) / 10;
            return $"{min:00}:{sec:00}.{cs:00}";
        }
    }
}
