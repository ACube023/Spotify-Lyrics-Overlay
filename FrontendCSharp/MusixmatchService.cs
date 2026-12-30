using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace SpotifyLyricsIsland
{
    public sealed class MusixmatchService : ILyricsProvider
    {
        private sealed record Identity(string Host, string AppId, string UserAgent, string AppVersion);

        // 順序即優先序。第一個 mint 出退化權杖就自動降到下一個。
        private static readonly Identity[] Identities =
        {
            new("apic-appmobile.musixmatch.com", "mac-ios-v2.0",
                "Musixmatch/1.40.8 (iPhone; iOS 17.5; Scale/3.00)", "1.40.8"),
            new("apic.musixmatch.com", "android-player-v1.0",
                "Musixmatch/7.12.1 (Linux; U; Android 14; en-US; Pixel 8)", "7.12.1")
        };

        private const double MatchFloor = 0.75;
        private const int MinCallGapSeconds = 2;
        private const int MinMintGapSeconds = 30;

        private readonly AppSettings _settings;
        private readonly HttpClient _http;
        private readonly MusixmatchTokenStore _store = new();
        private readonly SemaphoreSlim _mintGate = new(1, 1);
        private readonly SemaphoreSlim _pace = new(1, 1);
        private readonly string _cacheDir;

        private DateTime _lastMint = DateTime.MinValue;
        private DateTime _lastCall = DateTime.MinValue;
        private int _identityIndex;

        public string Name => "Musixmatch";

        private Identity Id => Identities[Math.Min(_identityIndex, Identities.Length - 1)];
        private string Base => $"https://{Id.Host}/ws/1.1/";

        public MusixmatchService(AppSettings settings)
        {
            _settings = settings;
            var handler = new SocketsHttpHandler
            {
                AutomaticDecompression = DecompressionMethods.All,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5)
            };
            _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
            _cacheDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SpotifyLyricsIsland", "cache");
            Directory.CreateDirectory(_cacheDir);
        }

        private HttpRequestMessage NewRequest(string url)
        {
            var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", Id.UserAgent);
            req.Headers.TryAddWithoutValidation("x-mxm-app-version", Id.AppVersion);
            req.Headers.TryAddWithoutValidation("cookie", "x-mxm-token-guid=");
            req.Headers.TryAddWithoutValidation("accept", "*/*");
            return req;
        }

        // ---------- 對外 ----------

        public async Task<LyricsResult> GetLyricsAsync(string title, string artist, string album, long durationMs)
        {
            if (string.IsNullOrWhiteSpace(title)) return new LyricsResult();
            try
            {
                string cacheFile = Path.Combine(_cacheDir, "mxm_" + SafeKey(artist, title) + ".json");
                if (File.Exists(cacheFile))
                {
                    try
                    {
                        var cachedLines = JsonSerializer.Deserialize<List<LyricLine>>(await File.ReadAllTextAsync(cacheFile));
                        if (cachedLines is { Count: > 0 })
                        {
                            return new LyricsResult { IsSynced = true, Lines = cachedLines, Source = Name };
                        }
                    }
                    catch { }
                }

                var result = await FetchAsync(title, artist, album, (int)(durationMs / 1000));
                result.Source = Name;

                if (result.Lines.Count > 0 && result.IsSynced)
                {
                    try
                    {
                        await File.WriteAllTextAsync(cacheFile, JsonSerializer.Serialize(result.Lines));
                    }
                    catch { }
                }
                return result;
            }
            catch { return new LyricsResult { Source = Name }; }
        }

        /// <summary>設定頁「取得匿名權杖」按鈕用。</summary>
        public async Task<string?> RequestAnonymousTokenValueAsync()
        {
            return await GetTokenAsync(forceMint: true, CancellationToken.None);
        }

        public async Task<bool> RequestAnonymousTokenAsync()
        {
            var tok = await GetTokenAsync(forceMint: true, CancellationToken.None);
            return !string.IsNullOrEmpty(tok);
        }

        public async Task<bool> ProbeAsync()
        {
            try
            {
                string? token = await GetTokenAsync(false, CancellationToken.None);
                return !string.IsNullOrEmpty(token);
            }
            catch
            {
                return false;
            }
        }

        public void ClearCachedToken() => _store.Clear();

        public string? PeekCachedToken()
        {
            foreach (var id in Identities)
            {
                var tok = _store.Load(id.Host, id.AppId);
                if (!string.IsNullOrEmpty(tok)) return tok;
            }
            return null;
        }

        // ---------- 權杖 ----------

        private async Task<string?> GetTokenAsync(bool forceMint, CancellationToken ct)
        {
            if (!forceMint)
            {
                string user = (_settings.MxmUserToken ?? "").Trim();
                if (user.Length > 0) return user;
                if (_store.Load(Id.Host, Id.AppId) is { } cached) return cached;
                if (!_settings.MxmAutoMint) return null;
            }

            await _mintGate.WaitAsync(ct);
            try
            {
                if (!forceMint && _store.Load(Id.Host, Id.AppId) is { } again) return again;
                if (!forceMint && DateTime.UtcNow - _lastMint < TimeSpan.FromSeconds(MinMintGapSeconds))
                    return _store.Load(Id.Host, Id.AppId);
                _lastMint = DateTime.UtcNow;

                string url = $"{Base}token.get?app_id={Uri.EscapeDataString(Id.AppId)}&format=json";
                using var resp = await _http.SendAsync(NewRequest(url), ct);
                if (!resp.IsSuccessStatusCode) return null;

                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStreamAsync(ct));
                var msg = doc.RootElement.GetProperty("message");
                if (msg.GetProperty("header").GetProperty("status_code").GetInt32() != 200) return null;
                if (!msg.GetProperty("body").TryGetProperty("user_token", out var tokEl)) return null;

                string token = tokEl.GetString() ?? "";
                if (MusixmatchTokenStore.IsDegenerate(token))
                {
                    _store.Clear();
                    if (_identityIndex < Identities.Length - 1)
                    {
                        _identityIndex++;
                        return await GetTokenAsync(true, ct);
                    }
                    return null;
                }

                _store.Save(Id.Host, Id.AppId, token);
                return token;
            }
            catch { return null; }
            finally { _mintGate.Release(); }
        }

        // ---------- 節流 ----------

        private async Task PaceAsync(CancellationToken ct)
        {
            await _pace.WaitAsync(ct);
            try
            {
                var wait = _lastCall.AddSeconds(MinCallGapSeconds) - DateTime.UtcNow;
                if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
                _lastCall = DateTime.UtcNow;
            }
            finally { _pace.Release(); }
        }

        // ---------- 查詢 ----------

        private async Task<LyricsResult> FetchAsync(string title, string artist, string album, int durationSec)
        {
            string? token = await GetTokenAsync(false, CancellationToken.None);
            if (string.IsNullOrEmpty(token)) return new LyricsResult();

            for (int attempt = 1; attempt <= 2; attempt++)
            {
                await PaceAsync(CancellationToken.None);

                var q = new Dictionary<string, string>
                {
                    ["format"] = "json",
                    ["namespace"] = "lyrics_richsynched",
                    ["optional_calls"] = "track.richsync",
                    ["richsync_compact_type"] = "words",
                    ["subtitle_format"] = "mxmrichsync",
                    ["app_id"] = Id.AppId,
                    ["usertoken"] = token,
                    ["q_track"] = title,
                    ["q_artist"] = artist,
                    ["q_artists"] = artist,
                    ["q_album"] = album ?? "",
                    ["f_subtitle_length"] = ""
                };
                if (durationSec > 0) q["q_duration"] = durationSec.ToString();

                string url = Base + "macro.subtitles.get?" +
                    string.Join("&", q.Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value)}"));

                using var resp = await _http.SendAsync(NewRequest(url));

                if ((int)resp.StatusCode == 429)
                {
                    await Task.Delay(4000 * attempt);
                    continue;
                }
                if (!resp.IsSuccessStatusCode) return new LyricsResult();

                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStreamAsync());
                var msg = doc.RootElement.GetProperty("message");
                var header = msg.GetProperty("header");
                int code = header.GetProperty("status_code").GetInt32();

                if (code == 401)
                {
                    bool renew = header.TryGetProperty("hint", out var h) && h.GetString() == "renew";
                    if (attempt == 1)
                    {
                        _store.Clear();
                        token = await GetTokenAsync(renew, CancellationToken.None);
                        if (string.IsNullOrEmpty(token)) return new LyricsResult();
                        continue;
                    }
                    return new LyricsResult();
                }

                if (code != 200) return new LyricsResult();

                var calls = msg.GetProperty("body").GetProperty("macro_calls");
                var matcher = calls.GetProperty("matcher.track.get").GetProperty("message");
                if (matcher.GetProperty("header").GetProperty("status_code").GetInt32() != 200)
                {
                    var fallback = await SearchAndFetchSubtitleAsync(token, title, artist);
                    return fallback;
                }

                var got = matcher.GetProperty("body").GetProperty("track");

                LyricsResult plainFallback = new();

                // 誘餌防護：標題與歌手正規化後都要過門檻（避免電影/版本後綴造成誤拒）
                string gotTitle = got.TryGetProperty("track_name", out var tn) ? (tn.GetString() ?? "") : "";
                string gotArtist = got.TryGetProperty("artist_name", out var an) ? (an.GetString() ?? "") : "";
                bool macroMatched =
                    Ratio(NormalizeMeta(title), NormalizeMeta(gotTitle)) >= MatchFloor &&
                    Ratio(NormalizeMeta(artist), NormalizeMeta(gotArtist)) >= MatchFloor;

                if (macroMatched)
                {
                    // 優先嘗試 RichSync 逐字歌詞
                    if (TryExtractRichSync(calls, out var richParsed) && richParsed.Lines.Count > 0)
                        return richParsed;

                    if (calls.TryGetProperty("track.subtitles.get", out var subCall) &&
                        subCall.TryGetProperty("message", out var subMsg) &&
                        subMsg.TryGetProperty("header", out var subHdr) &&
                        subHdr.TryGetProperty("status_code", out var subCode) &&
                        subCode.GetInt32() == 200 &&
                        subMsg.TryGetProperty("body", out var subBodyObj) &&
                        subBodyObj.TryGetProperty("subtitle_list", out var subList) &&
                        subList.ValueKind == JsonValueKind.Array &&
                        subList.GetArrayLength() > 0)
                    {
                        var firstSub = subList[0];
                        if (firstSub.TryGetProperty("subtitle", out var subObj) &&
                            subObj.TryGetProperty("subtitle_body", out var sbEl))
                        {
                            var parsed = ParseSubtitle(sbEl.GetString() ?? "");
                            if (parsed.Lines.Count > 0) return parsed;
                        }
                    }

                    if (calls.TryGetProperty("track.lyrics.get", out var lyrCall) &&
                        lyrCall.TryGetProperty("message", out var lyrMsg) &&
                        lyrMsg.TryGetProperty("header", out var lyrHdr) &&
                        lyrHdr.TryGetProperty("status_code", out var lyrCode) &&
                        lyrCode.GetInt32() == 200 &&
                        lyrMsg.TryGetProperty("body", out var lyrBodyObj) &&
                        lyrBodyObj.TryGetProperty("lyrics", out var lyr))
                    {
                        int restricted = lyr.TryGetProperty("restricted", out var rr) ? rr.GetInt32() : 0;
                        if (restricted == 0 && lyr.TryGetProperty("lyrics_body", out var lb))
                        {
                            var plain = ParsePlainLyrics(lb.GetString() ?? "");
                            if (plain.Lines.Count > 0) plainFallback = plain;
                        }
                    }
                }

                // 備援：macro.subtitles.get 未拿到同步歌詞或配到無字幕版本時，用 track.search + track.subtitle.get 找最高評分且有字幕的版本
                var searched = await SearchAndFetchSubtitleAsync(token, title, artist);
                if (searched.Lines.Count > 0 && searched.IsSynced) return searched;
                if (plainFallback.Lines.Count == 0 && searched.Lines.Count > 0) plainFallback = searched;

                return plainFallback;
            }
            return new LyricsResult();
        }

        private async Task<LyricsResult> SearchAndFetchSubtitleAsync(string token, string title, string artist)
        {
            try
            {
                await PaceAsync(CancellationToken.None);
                string normTitle = NormalizeMeta(title);
                string normArtist = NormalizeMeta(artist);
                string searchUrl = $"{Base}track.search?app_id={Uri.EscapeDataString(Id.AppId)}&format=json" +
                                   $"&usertoken={Uri.EscapeDataString(token)}" +
                                   $"&q_track={Uri.EscapeDataString(normTitle)}" +
                                   $"&q_artist={Uri.EscapeDataString(normArtist)}" +
                                   $"&page_size=5&s_track_rating=desc";

                using var resp = await _http.SendAsync(NewRequest(searchUrl));
                if (!resp.IsSuccessStatusCode) return new LyricsResult();

                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStreamAsync());
                var msg = doc.RootElement.GetProperty("message");
                if (msg.GetProperty("header").GetProperty("status_code").GetInt32() != 200)
                    return new LyricsResult();

                if (!msg.TryGetProperty("body", out var body) ||
                    !body.TryGetProperty("track_list", out var list) ||
                    list.ValueKind != JsonValueKind.Array)
                    return new LyricsResult();

                long bestSubTrackId = 0;
                long bestLyrTrackId = 0;

                foreach (var item in list.EnumerateArray())
                {
                    if (!item.TryGetProperty("track", out var t)) continue;
                    string tn = t.TryGetProperty("track_name", out var tnEl) ? (tnEl.GetString() ?? "") : "";
                    string an = t.TryGetProperty("artist_name", out var anEl) ? (anEl.GetString() ?? "") : "";
                    if (Ratio(normTitle, NormalizeMeta(tn)) < MatchFloor) continue;
                    if (Ratio(normArtist, NormalizeMeta(an)) < MatchFloor) continue;

                    long tid = t.TryGetProperty("track_id", out var tidEl) ? tidEl.GetInt64() : 0;
                    int hasSub = t.TryGetProperty("has_subtitles", out var hsEl) ? hsEl.GetInt32() : 0;
                    int hasLyr = t.TryGetProperty("has_lyrics", out var hlEl) ? hlEl.GetInt32() : 0;
                    if (tid <= 0) continue;

                    if (hasSub == 1 && bestSubTrackId == 0) bestSubTrackId = tid;
                    if (hasLyr == 1 && bestLyrTrackId == 0) bestLyrTrackId = tid;
                }

                if (bestSubTrackId > 0)
                {
                    await PaceAsync(CancellationToken.None);
                    string subUrl = $"{Base}track.subtitle.get?app_id={Uri.EscapeDataString(Id.AppId)}&format=json" +
                                    $"&usertoken={Uri.EscapeDataString(token)}&track_id={bestSubTrackId}&subtitle_format=lrc";
                    using var subResp = await _http.SendAsync(NewRequest(subUrl));
                    if (subResp.IsSuccessStatusCode)
                    {
                        using var subDoc = JsonDocument.Parse(await subResp.Content.ReadAsStreamAsync());
                        var sm = subDoc.RootElement.GetProperty("message");
                        if (sm.GetProperty("header").GetProperty("status_code").GetInt32() == 200 &&
                            sm.TryGetProperty("body", out var sb) &&
                            sb.TryGetProperty("subtitle", out var subObj) &&
                            subObj.TryGetProperty("subtitle_body", out var sbText))
                        {
                            var parsed = ParseSubtitle(sbText.GetString() ?? "");
                            if (parsed.Lines.Count > 0) return parsed;
                        }
                    }
                }

                if (bestLyrTrackId > 0)
                {
                    await PaceAsync(CancellationToken.None);
                    string lyrUrl = $"{Base}track.lyrics.get?app_id={Uri.EscapeDataString(Id.AppId)}&format=json" +
                                    $"&usertoken={Uri.EscapeDataString(token)}&track_id={bestLyrTrackId}";
                    using var lyrResp = await _http.SendAsync(NewRequest(lyrUrl));
                    if (lyrResp.IsSuccessStatusCode)
                    {
                        using var lyrDoc = JsonDocument.Parse(await lyrResp.Content.ReadAsStreamAsync());
                        var lm = lyrDoc.RootElement.GetProperty("message");
                        if (lm.GetProperty("header").GetProperty("status_code").GetInt32() == 200 &&
                            lm.TryGetProperty("body", out var lbObj) &&
                            lbObj.TryGetProperty("lyrics", out var lyrObj))
                        {
                            int restricted = lyrObj.TryGetProperty("restricted", out var rr) ? rr.GetInt32() : 0;
                            if (restricted == 0 && lyrObj.TryGetProperty("lyrics_body", out var lbEl))
                            {
                                var plain = ParsePlainLyrics(lbEl.GetString() ?? "");
                                if (plain.Lines.Count > 0) return plain;
                            }
                        }
                    }
                }
            }
            catch { }
            return new LyricsResult();
        }

        private static readonly Regex RichSyncWordTag = new(@"<(\d+)>", RegexOptions.Compiled);

        private static bool TryExtractRichSync(JsonElement calls, out LyricsResult parsed)
        {
            parsed = new LyricsResult();
            try
            {
                if (calls.TryGetProperty("track.richsync.get", out var rsCall) &&
                    rsCall.TryGetProperty("message", out var rsMsg) &&
                    rsMsg.TryGetProperty("header", out var rsHdr) &&
                    rsHdr.TryGetProperty("status_code", out var rsCode) &&
                    rsCode.GetInt32() == 200 &&
                    rsMsg.TryGetProperty("body", out var rsBodyObj) &&
                    rsBodyObj.TryGetProperty("richsync", out var rsObj) &&
                    rsObj.TryGetProperty("richsync_body", out var rbEl) &&
                    rbEl.ValueKind == JsonValueKind.String)
                {
                    parsed = ParseRichSync(rbEl.GetString() ?? "");
                    return parsed.Lines.Count > 0;
                }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// 解析 Musixmatch RichSync JSON 陣列：[{ "ts": 12.34, "te": 15.20, "l": "Hello", "x": "<0>He<200>llo" }]
        /// ts/te 為秒(浮點)，x 內 &lt;n&gt; 為相對 ts 的毫秒偏移。
        /// </summary>
        public static LyricsResult ParseRichSync(string richsyncBodyJson)
        {
            var result = new LyricsResult { IsSynced = true };
            if (string.IsNullOrWhiteSpace(richsyncBodyJson)) return new LyricsResult();

            try
            {
                using var doc = JsonDocument.Parse(richsyncBodyJson);
                if (doc.RootElement.ValueKind != JsonValueKind.Array)
                    return new LyricsResult();

                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    if (!item.TryGetProperty("ts", out var tsEl) || tsEl.ValueKind != JsonValueKind.Number)
                        continue;

                    long lineStartMs = (long)Math.Round(tsEl.GetDouble() * 1000.0);
                    long lineEndMs = item.TryGetProperty("te", out var teEl) && teEl.ValueKind == JsonValueKind.Number
                        ? (long)Math.Round(teEl.GetDouble() * 1000.0)
                        : lineStartMs + 3000L;
                    string fallbackLine = item.TryGetProperty("l", out var lEl) && lEl.ValueKind == JsonValueKind.String
                        ? lEl.GetString() ?? ""
                        : "";
                    string xRaw = item.TryGetProperty("x", out var xEl) && xEl.ValueKind == JsonValueKind.String
                        ? xEl.GetString() ?? ""
                        : "";

                    var line = new LyricLine { TimeMs = lineStartMs };

                    if (!string.IsNullOrEmpty(xRaw))
                    {
                        var matches = RichSyncWordTag.Matches(xRaw);
                        if (matches.Count > 0)
                        {
                            string leadingPrefix = matches[0].Index > 0 ? xRaw[..matches[0].Index] : "";
                            var sb = new System.Text.StringBuilder();

                            for (int i = 0; i < matches.Count; i++)
                            {
                                var m = matches[i];
                                if (!long.TryParse(m.Groups[1].Value, out long relMs)) continue;
                                long wStart = lineStartMs + relMs;
                                int txtStart = m.Index + m.Length;
                                int txtEnd = (i + 1 < matches.Count) ? matches[i + 1].Index : xRaw.Length;
                                string wText = xRaw.Substring(txtStart, txtEnd - txtStart);
                                if (i == 0 && leadingPrefix.Length > 0)
                                    wText = leadingPrefix + wText;

                                long wEnd;
                                if (i + 1 < matches.Count && long.TryParse(matches[i + 1].Groups[1].Value, out long nextRelMs))
                                    wEnd = lineStartMs + nextRelMs;
                                else
                                    wEnd = Math.Max(wStart + 20L, lineEndMs);

                                if (wText.Length > 0)
                                {
                                    line.Words.Add(new LyricWord
                                    {
                                        StartMs = wStart,
                                        EndMs = Math.Max(wStart + 20L, wEnd),
                                        Text = wText
                                    });
                                    sb.Append(wText);
                                }
                            }

                            line.Text = sb.ToString();
                        }
                    }

                    if (string.IsNullOrEmpty(line.Text))
                        line.Text = fallbackLine;

                    if (!string.IsNullOrWhiteSpace(line.Text))
                        result.Lines.Add(line);
                }

                result.Lines = result.Lines.OrderBy(l => l.TimeMs).ToList();
                if (result.Lines.Count == 0) result.IsSynced = false;
            }
            catch
            {
                return new LyricsResult();
            }

            return result;
        }

        private static LyricsResult ParsePlainLyrics(string body)
        {
            var plain = new LyricsResult { IsSynced = false };
            var rows = body
                .Split('\n')
                .Select(x => x.Trim())
                .Where(x => x.Length > 0 && !x.StartsWith("*******"))
                .ToList();
            for (int i = 0; i < rows.Count; i++)
                plain.Lines.Add(new LyricLine { TimeMs = i * 3000L, Text = rows[i] });
            return plain;
        }

        // ---------- 解析：JSON cue 陣列與 LRC 兩種都要吃 ----------

        private static readonly Regex LrcRx =
            new(@"\[(\d{1,3}):(\d{1,2})(?:[.:](\d{1,3}))?\]", RegexOptions.Compiled);

        private static LyricsResult ParseSubtitle(string body)
        {
            var byJson = ParseSubtitleJson(body);
            if (byJson.Lines.Count > 0) return byJson;

            var result = new LyricsResult { IsSynced = true };
            foreach (var raw in body.Split('\n'))
            {
                var m = LrcRx.Match(raw);
                if (!m.Success) continue;

                string text = LrcRx.Replace(raw, "").Trim();
                if (text.Length == 0) text = "♪";

                int ms = 0;
                if (m.Groups[3].Success)
                {
                    string frac = m.Groups[3].Value.PadRight(3, '0');
                    ms = int.Parse(frac[..3]);
                }

                long total = (long.Parse(m.Groups[1].Value) * 60 + long.Parse(m.Groups[2].Value)) * 1000 + ms;
                result.Lines.Add(new LyricLine { TimeMs = total, Text = text });
            }

            result.Lines = result.Lines.OrderBy(l => l.TimeMs).ToList();
            return result;
        }

        private static LyricsResult ParseSubtitleJson(string json)
        {
            var result = new LyricsResult { IsSynced = true };
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Array) return new LyricsResult();

                foreach (var cue in doc.RootElement.EnumerateArray())
                {
                    if (!cue.TryGetProperty("time", out var t)) continue;
                    if (!cue.TryGetProperty("text", out var tx)) continue;

                    double sec = t.GetProperty("minutes").GetDouble() * 60
                               + t.GetProperty("seconds").GetDouble()
                               + t.GetProperty("hundredths").GetDouble() / 100.0;

                    string text = tx.GetString() ?? "";
                    result.Lines.Add(new LyricLine
                    {
                        TimeMs = (long)Math.Round(sec * 1000),
                        Text = text.Length == 0 ? "♪" : text
                    });
                }

                result.Lines = result.Lines.OrderBy(l => l.TimeMs).ToList();
            }
            catch { return new LyricsResult(); }
            return result;
        }

        private static readonly Regex MetaParenRx =
            new(@"\s*[\(\[（【].*?[\)\]）】]", RegexOptions.Compiled);

        private static string NormalizeMeta(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            string t = MetaParenRx.Replace(s, "").Trim();
            int dash = t.IndexOf(" - ", StringComparison.Ordinal);
            if (dash > 0) t = t[..dash].Trim();
            return t;
        }

        private static double Ratio(string a, string b)
        {
            a = a.Trim().ToLowerInvariant();
            b = b.Trim().ToLowerInvariant();
            if (a.Length == 0 || b.Length == 0) return 0;

            int n = a.Length, m = b.Length;
            var prev = new int[m + 1];
            var cur = new int[m + 1];
            for (int j = 0; j <= m; j++) prev[j] = j;

            for (int i = 1; i <= n; i++)
            {
                cur[0] = i;
                for (int j = 1; j <= m; j++)
                {
                    cur[j] = Math.Min(
                        Math.Min(prev[j] + 1, cur[j - 1] + 1),
                        prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
                }
                (prev, cur) = (cur, prev);
            }

            return 1.0 - (double)prev[m] / Math.Max(n, m);
        }

        private static string SafeKey(string artist, string title)
        {
            string key = $"{artist}_{title}";
            foreach (char c in Path.GetInvalidFileNameChars()) key = key.Replace(c, '_');
            return key.Length > 90 ? key[..90] : key;
        }
    }
}
