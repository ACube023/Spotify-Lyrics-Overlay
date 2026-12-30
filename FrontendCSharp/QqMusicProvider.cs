using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace SpotifyLyricsIsland
{
    public sealed class QqMusicProvider : LyricsProviderBase
    {
        private readonly AppSettings _settings;
        private readonly CredentialBroker? _broker;

        private static readonly byte[] QrcKey = Encoding.ASCII.GetBytes("!@#)(*$%123ZXC!@!@#)(NHL");
        private static readonly Regex LyricContentAttr = new(@"LyricContent=""([^""]*)""", RegexOptions.Compiled);
        private static readonly Regex LyricContentElem = new(@"<LyricContent>(.*?)</LyricContent>", RegexOptions.Compiled | RegexOptions.Singleline);
        private static readonly Regex QrcLine = new(@"^\[(\d+),(\d+)\](.*)$", RegexOptions.Compiled);
        private static readonly Regex QrcWord = new(@"\((\d+),(\d+)\)([^(]*)", RegexOptions.Compiled);

        public override string Name => "QQ Music";
        protected override string CachePrefix => "qq";

        public QqMusicProvider(AppSettings settings, CredentialBroker? broker = null)
        {
            _settings = settings;
            _broker = broker;
        }

        private HttpRequestMessage CreateRequest(HttpMethod method, string url, HttpContent? content = null, string? cookieOverride = null)
        {
            var req = new HttpRequestMessage(method, url) { Content = content };
            req.Headers.TryAddWithoutValidation("Referer", "https://y.qq.com/");
            req.Headers.TryAddWithoutValidation("Origin", "https://y.qq.com");
            string cookie = cookieOverride ?? (_settings.QqCookie ?? "").Trim();
            if (cookie.Length > 0)
                req.Headers.TryAddWithoutValidation("Cookie", cookie);
            return req;
        }

        private async Task<HttpResponseMessage> SendWithQqFallbackAsync(HttpMethod method, string url, Func<HttpContent?>? contentFactory = null)
        {
            var resp = await SharedHttp.SendAsync(CreateRequest(method, url, contentFactory?.Invoke()));
            if ((int)resp.StatusCode == 403 && _broker != null && string.IsNullOrWhiteSpace(_settings.QqCookie))
            {
                resp.Dispose();
                string cookie = await _broker.GetQqCookieAsync(forceRefresh: true);
                return await SharedHttp.SendAsync(CreateRequest(method, url, contentFactory?.Invoke(), cookie));
            }
            return resp;
        }

        protected override async Task<LyricsResult> FetchInternalAsync(string title, string artist, string album, long durationMs)
        {
            string query = $"{Clean(title)} {PrimaryArtist(artist)}".Trim();
            string searchUrl = $"https://c.y.qq.com/soso/fcgi-bin/client_search_cp?w={Uri.EscapeDataString(query)}&format=json&n=10&p=1&cr=1&t=0&aggr=1&lossless=0&new_json=1";

            using var searchResp = await SendWithQqFallbackAsync(HttpMethod.Get, searchUrl);
            string searchBody = await searchResp.Content.ReadAsStringAsync();
            if (!searchResp.IsSuccessStatusCode)
            {
                LogUnexpectedResponse(searchUrl, (int)searchResp.StatusCode, searchBody);
                return new LyricsResult();
            }

            string bestMid = "";
            int bestScore = -1;

            try
            {
                using var doc = JsonDocument.Parse(searchBody);
                if (!doc.RootElement.TryGetProperty("data", out var dataEl) ||
                    !dataEl.TryGetProperty("song", out var songObj) ||
                    !songObj.TryGetProperty("list", out var listEl) ||
                    listEl.ValueKind != JsonValueKind.Array)
                {
                    LogUnexpectedResponse(searchUrl, (int)searchResp.StatusCode, searchBody);
                    return new LyricsResult();
                }

                foreach (var item in listEl.EnumerateArray())
                {
                    string mid = item.TryGetProperty("mid", out var midEl) ? midEl.GetString() ?? "" : "";
                    if (string.IsNullOrEmpty(mid)) continue;

                    string gotTitle = item.TryGetProperty("title", out var tEl) ? tEl.GetString() ?? "" : "";
                    string gotArtist = "";
                    if (item.TryGetProperty("singer", out var sEl) && sEl.ValueKind == JsonValueKind.Array)
                    {
                        var names = new List<string>();
                        foreach (var s in sEl.EnumerateArray())
                        {
                            if (s.TryGetProperty("name", out var sn) && sn.ValueKind == JsonValueKind.String)
                                names.Add(sn.GetString() ?? "");
                        }
                        gotArtist = string.Join(", ", names);
                    }
                    long gotDurMs = item.TryGetProperty("interval", out var iEl) && iEl.ValueKind == JsonValueKind.Number
                        ? iEl.GetInt64() * 1000L : 0;

                    int sc = Score(title, artist, durationMs, gotTitle, gotArtist, gotDurMs);
                    if (sc > bestScore)
                    {
                        bestScore = sc;
                        bestMid = mid;
                    }
                }
            }
            catch
            {
                LogUnexpectedResponse(searchUrl, (int)searchResp.StatusCode, searchBody);
                return new LyricsResult();
            }

            if (string.IsNullOrEmpty(bestMid) || bestScore < 60)
                return new LyricsResult();

            string lyricUrl = "https://u.y.qq.com/cgi-bin/musicu.fcg";
            string payloadJson = JsonSerializer.Serialize(new
            {
                comm = new { uin = "0", format = "json", ct = 24, cv = 0 },
                req = new
                {
                    module = "music.musichallSong.PlayLyricInfo",
                    method = "GetPlayLyricInfo",
                    param = new
                    {
                        songMid = bestMid,
                        crypt = 1,
                        lrc_t = 0,
                        qrc = 1,
                        qrc_t = 0,
                        trans = 1,
                        trans_t = 0,
                        roma = 0,
                        roma_t = 0,
                        type = 1
                    }
                }
            });

            using var lyricResp = await SendWithQqFallbackAsync(
                HttpMethod.Post,
                lyricUrl,
                () => new StringContent(payloadJson, Encoding.UTF8, "application/json"));
            string lyricBody = await lyricResp.Content.ReadAsStringAsync();
            if (!lyricResp.IsSuccessStatusCode)
            {
                LogUnexpectedResponse(lyricUrl, (int)lyricResp.StatusCode, lyricBody);
                return new LyricsResult();
            }

            try
            {
                using var doc = JsonDocument.Parse(lyricBody);
                if (!doc.RootElement.TryGetProperty("req", out var reqEl) ||
                    !reqEl.TryGetProperty("data", out var dataEl) ||
                    !dataEl.TryGetProperty("lyric", out var lyrEl) ||
                    lyrEl.ValueKind != JsonValueKind.String)
                {
                    LogUnexpectedResponse(lyricUrl, (int)lyricResp.StatusCode, lyricBody);
                    return new LyricsResult();
                }

                string hex = lyrEl.GetString() ?? "";
                if (string.IsNullOrWhiteSpace(hex))
                    return new LyricsResult();

                string decrypted = DecryptQrcHex(hex);
                var qrcLines = ParseQrc(decrypted);
                if (qrcLines.Count > 0)
                    return new LyricsResult { IsSynced = true, Lines = qrcLines, Source = Name };

                var lrcLines = ParseLrc(decrypted);
                if (lrcLines.Count > 0)
                    return new LyricsResult { IsSynced = true, Lines = lrcLines, Source = Name };
            }
            catch
            {
                LogUnexpectedResponse(lyricUrl, (int)lyricResp.StatusCode, lyricBody);
            }

            return new LyricsResult();
        }

        public async Task<bool> ProbeAsync()
        {
            try
            {
                string url = "https://c.y.qq.com/soso/fcgi-bin/client_search_cp?w=%E6%99%B4%E5%A4%A9&format=json&n=3&p=1&cr=1&t=0&aggr=1&lossless=0&new_json=1";
                using var resp = await SendWithQqFallbackAsync(HttpMethod.Get, url);
                if (!resp.IsSuccessStatusCode) return false;
                string body = await resp.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(body);
                return doc.RootElement.TryGetProperty("data", out var dataEl) &&
                       dataEl.TryGetProperty("song", out var songObj) &&
                       songObj.TryGetProperty("list", out var listEl) &&
                       listEl.ValueKind == JsonValueKind.Array &&
                       listEl.GetArrayLength() > 0;
            }
            catch
            {
                return false;
            }
        }

        public static string DecryptQrcHex(string hex)
        {
            if (string.IsNullOrWhiteSpace(hex)) return string.Empty;
            string cleaned = hex.Trim();
            int usableLen = (cleaned.Length / 16) * 16;
            if (usableLen <= 0) return string.Empty;

            byte[] encrypted = Convert.FromHexString(cleaned[..usableLen]);
            byte[] decrypted = new byte[encrypted.Length];

            using (var tdes = TripleDES.Create())
            {
                tdes.Key = QrcKey;
                tdes.Mode = CipherMode.ECB;
                tdes.Padding = PaddingMode.None;
                using var transform = tdes.CreateDecryptor();
                transform.TransformBlock(encrypted, 0, encrypted.Length, decrypted, 0);
            }

            using var input = new MemoryStream(decrypted);
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            zlib.CopyTo(output);
            return Encoding.UTF8.GetString(output.ToArray());
        }

        public static List<LyricLine> ParseQrc(string xmlOrText)
        {
            var lines = new List<LyricLine>();
            if (string.IsNullOrWhiteSpace(xmlOrText)) return lines;

            string content = xmlOrText;
            var attrMatch = LyricContentAttr.Match(xmlOrText);
            if (attrMatch.Success)
            {
                content = attrMatch.Groups[1].Value;
            }
            else
            {
                var elemMatch = LyricContentElem.Match(xmlOrText);
                if (elemMatch.Success)
                    content = elemMatch.Groups[1].Value;
            }

            content = content.Replace("&apos;", "'");

            foreach (var rawLine in content.Split('\n'))
            {
                string line = rawLine.Trim();
                if (line.Length == 0 || line[0] != '[') continue;

                var lm = QrcLine.Match(line);
                if (!lm.Success) continue;

                if (!long.TryParse(lm.Groups[1].Value, out long lineStart)) continue;
                string body = lm.Groups[3].Value;

                var words = new List<LyricWord>();
                foreach (Match wm in QrcWord.Matches(body))
                {
                    if (!long.TryParse(wm.Groups[1].Value, out long wStart)) continue;
                    if (!long.TryParse(wm.Groups[2].Value, out long wDur)) continue;
                    string txt = wm.Groups[3].Value;
                    if (txt.Length == 0) continue;

                    if (wStart < lineStart)
                        wStart += lineStart;

                    words.Add(new LyricWord
                    {
                        StartMs = wStart,
                        EndMs = wStart + Math.Max(20L, wDur),
                        Text = txt
                    });
                }

                if (words.Count == 0) continue;

                lines.Add(new LyricLine
                {
                    TimeMs = lineStart,
                    Text = string.Concat(words.ConvertAll(w => w.Text)),
                    Words = words
                });
            }

            return lines;
        }
    }
}
