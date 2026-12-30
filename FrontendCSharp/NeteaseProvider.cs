using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace SpotifyLyricsIsland
{
    public sealed class NeteaseProvider : LyricsProviderBase
    {
        private readonly AppSettings _settings;
        private readonly CredentialBroker? _broker;

        private static readonly Regex YrcLine = new(@"^\[(\d+),(\d+)\](.*)$", RegexOptions.Compiled);
        private static readonly Regex YrcWord = new(@"\((\d+),(\d+),\d+\)([^(]*)", RegexOptions.Compiled);

        public override string Name => "NetEase";
        protected override string CachePrefix => "netease";

        public NeteaseProvider(AppSettings settings, CredentialBroker? broker = null)
        {
            _settings = settings;
            _broker = broker;
        }

        private async Task<HttpRequestMessage> CreateRequestAsync(HttpMethod method, string url, HttpContent? content = null, bool forceRefreshCookie = false)
        {
            var req = new HttpRequestMessage(method, url) { Content = content };
            req.Headers.TryAddWithoutValidation("Referer", "https://music.163.com/");
            string cookie = (_settings.NeteaseCookie ?? "").Trim();
            if (cookie.Length == 0 && _broker != null)
                cookie = await _broker.GetNeteaseCookieAsync(forceRefreshCookie);
            if (cookie.Length > 0)
                req.Headers.TryAddWithoutValidation("Cookie", cookie);
            return req;
        }

        private async Task<HttpResponseMessage> SendWithAuthRetryAsync(Func<string, HttpRequestMessage> buildReq)
        {
            string cookie = (_settings.NeteaseCookie ?? "").Trim();
            if (cookie.Length == 0 && _broker != null)
                cookie = await _broker.GetNeteaseCookieAsync();

            var resp = await SharedHttp.SendAsync(buildReq(cookie));
            int code = (int)resp.StatusCode;
            if ((code == 301 || code == 460) && _broker != null && string.IsNullOrWhiteSpace(_settings.NeteaseCookie))
            {
                resp.Dispose();
                _broker.InvalidateNetease();
                cookie = await _broker.GetNeteaseCookieAsync(forceRefresh: true);
                return await SharedHttp.SendAsync(buildReq(cookie));
            }
            return resp;
        }

        protected override async Task<LyricsResult> FetchInternalAsync(string title, string artist, string album, long durationMs)
        {
            string query = $"{Clean(title)} {PrimaryArtist(artist)}".Trim();
            string searchUrl = "https://music.163.com/api/search/get";
            var formPairs = new[]
            {
                new KeyValuePair<string, string>("s", query),
                new KeyValuePair<string, string>("type", "1"),
                new KeyValuePair<string, string>("limit", "10"),
                new KeyValuePair<string, string>("offset", "0")
            };

            using var searchResp = await SendWithAuthRetryAsync(cookie =>
            {
                var req = new HttpRequestMessage(HttpMethod.Post, searchUrl)
                {
                    Content = new FormUrlEncodedContent(formPairs)
                };
                req.Headers.TryAddWithoutValidation("Referer", "https://music.163.com/");
                if (cookie.Length > 0)
                    req.Headers.TryAddWithoutValidation("Cookie", cookie);
                return req;
            });
            string searchBody = await searchResp.Content.ReadAsStringAsync();
            if (!searchResp.IsSuccessStatusCode)
            {
                LogUnexpectedResponse(searchUrl, (int)searchResp.StatusCode, searchBody);
                return new LyricsResult();
            }

            long bestId = 0;
            int bestScore = -1;

            try
            {
                using var doc = JsonDocument.Parse(searchBody);
                if (!doc.RootElement.TryGetProperty("result", out var resEl) ||
                    !resEl.TryGetProperty("songs", out var songs) ||
                    songs.ValueKind != JsonValueKind.Array)
                {
                    LogUnexpectedResponse(searchUrl, (int)searchResp.StatusCode, searchBody);
                    return new LyricsResult();
                }

                foreach (var song in songs.EnumerateArray())
                {
                    long id = song.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.Number
                        ? idEl.GetInt64() : 0;
                    if (id <= 0) continue;

                    string gotTitle = song.TryGetProperty("name", out var nameEl) ? nameEl.GetString() ?? "" : "";
                    string gotArtist = "";
                    if (song.TryGetProperty("artists", out var arEl) && arEl.ValueKind == JsonValueKind.Array)
                    {
                        var names = new List<string>();
                        foreach (var a in arEl.EnumerateArray())
                        {
                            if (a.TryGetProperty("name", out var an) && an.ValueKind == JsonValueKind.String)
                                names.Add(an.GetString() ?? "");
                        }
                        gotArtist = string.Join(", ", names);
                    }
                    long gotDurMs = song.TryGetProperty("duration", out var dEl) && dEl.ValueKind == JsonValueKind.Number
                        ? dEl.GetInt64() : 0;

                    int sc = Score(title, artist, durationMs, gotTitle, gotArtist, gotDurMs);
                    if (sc > bestScore)
                    {
                        bestScore = sc;
                        bestId = id;
                    }
                }
            }
            catch
            {
                LogUnexpectedResponse(searchUrl, (int)searchResp.StatusCode, searchBody);
                return new LyricsResult();
            }

            if (bestId <= 0 || bestScore < 60)
                return new LyricsResult();

            string lyricUrl = $"https://music.163.com/api/song/lyric?id={bestId}&lv=-1&kv=-1&tv=-1&yv=-1&ytv=-1&yrv=-1&realIP=116.25.146.177";
            using var lyricResp = await SendWithAuthRetryAsync(cookie =>
            {
                var req = new HttpRequestMessage(HttpMethod.Get, lyricUrl);
                req.Headers.TryAddWithoutValidation("Referer", "https://music.163.com/");
                if (cookie.Length > 0)
                    req.Headers.TryAddWithoutValidation("Cookie", cookie);
                return req;
            });
            string lyricBody = await lyricResp.Content.ReadAsStringAsync();
            if (!lyricResp.IsSuccessStatusCode)
            {
                LogUnexpectedResponse(lyricUrl, (int)lyricResp.StatusCode, lyricBody);
                return new LyricsResult();
            }

            try
            {
                using var doc = JsonDocument.Parse(lyricBody);
                var root = doc.RootElement;

                if (root.TryGetProperty("yrc", out var yrcObj) &&
                    yrcObj.ValueKind == JsonValueKind.Object &&
                    yrcObj.TryGetProperty("lyric", out var yrcTextEl) &&
                    yrcTextEl.ValueKind == JsonValueKind.String)
                {
                    string yrc = yrcTextEl.GetString() ?? "";
                    var lines = ParseYrc(yrc);
                    if (lines.Count > 0)
                        return new LyricsResult { IsSynced = true, Lines = lines, Source = Name };
                }

                if (root.TryGetProperty("lrc", out var lrcObj) &&
                    lrcObj.ValueKind == JsonValueKind.Object &&
                    lrcObj.TryGetProperty("lyric", out var lrcTextEl) &&
                    lrcTextEl.ValueKind == JsonValueKind.String)
                {
                    string lrc = lrcTextEl.GetString() ?? "";
                    var lines = ParseLrc(lrc);
                    if (lines.Count > 0)
                        return new LyricsResult { IsSynced = true, Lines = lines, Source = Name };
                }
            }
            catch
            {
                LogUnexpectedResponse(lyricUrl, (int)lyricResp.StatusCode, lyricBody);
            }

            return new LyricsResult();
        }

        public async Task<(bool Ok, bool CanWordSync)> ProbeAsync()
        {
            try
            {
                string searchUrl = "https://music.163.com/api/search/get";
                var form = new FormUrlEncodedContent(new[]
                {
                    new KeyValuePair<string, string>("s", "晴天"),
                    new KeyValuePair<string, string>("type", "1"),
                    new KeyValuePair<string, string>("limit", "3"),
                    new KeyValuePair<string, string>("offset", "0")
                });
                using var req = await CreateRequestAsync(HttpMethod.Post, searchUrl, form);
                using var resp = await SharedHttp.SendAsync(req);
                if (!resp.IsSuccessStatusCode) return (false, false);

                string body = await resp.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(body);
                if (!doc.RootElement.TryGetProperty("result", out var resEl) ||
                    !resEl.TryGetProperty("songs", out var songs) ||
                    songs.ValueKind != JsonValueKind.Array ||
                    songs.GetArrayLength() == 0)
                    return (false, false);

                long id = songs[0].TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.Number
                    ? idEl.GetInt64() : 0;
                if (id <= 0) return (true, false);

                string lyricUrl = $"https://music.163.com/api/song/lyric?id={id}&lv=-1&kv=-1&tv=-1&yv=-1&ytv=-1&yrv=-1&realIP=116.25.146.177";
                using var lReq = await CreateRequestAsync(HttpMethod.Get, lyricUrl);
                using var lResp = await SharedHttp.SendAsync(lReq);
                if (!lResp.IsSuccessStatusCode) return (true, false);

                string lBody = await lResp.Content.ReadAsStringAsync();
                using var lDoc = JsonDocument.Parse(lBody);
                bool hasYrc = lDoc.RootElement.TryGetProperty("yrc", out var yrcObj) &&
                              yrcObj.ValueKind == JsonValueKind.Object &&
                              yrcObj.TryGetProperty("lyric", out var yrcEl) &&
                              yrcEl.ValueKind == JsonValueKind.String &&
                              !string.IsNullOrWhiteSpace(yrcEl.GetString());
                return (true, hasYrc);
            }
            catch
            {
                return (false, false);
            }
        }

        public static List<LyricLine> ParseYrc(string yrcContent)
        {
            var lines = new List<LyricLine>();
            if (string.IsNullOrWhiteSpace(yrcContent)) return lines;

            foreach (var rawLine in yrcContent.Split('\n'))
            {
                string line = rawLine.Trim();
                if (line.Length == 0 || line[0] != '[') continue;

                var lm = YrcLine.Match(line);
                if (!lm.Success) continue;

                if (!long.TryParse(lm.Groups[1].Value, out long lineStart)) continue;
                string body = lm.Groups[3].Value;

                var words = new List<LyricWord>();
                foreach (Match wm in YrcWord.Matches(body))
                {
                    if (!long.TryParse(wm.Groups[1].Value, out long wStart)) continue;
                    if (!long.TryParse(wm.Groups[2].Value, out long wDurCs)) continue;
                    string txt = wm.Groups[3].Value;
                    if (txt.Length == 0) continue;

                    long wDurMs = wDurCs * 10L;
                    words.Add(new LyricWord
                    {
                        StartMs = wStart,
                        EndMs = wStart + Math.Max(20L, wDurMs),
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
