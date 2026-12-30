using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace SpotifyLyricsIsland
{
    public sealed class KugouProvider : LyricsProviderBase
    {
        private static readonly byte[] KrcKey =
            { 64, 71, 97, 119, 94, 50, 116, 71, 81, 54, 49, 45, 206, 210, 110, 105 };

        private static readonly Regex OffsetTag = new(@"^\[offset:\s*([+-]?\d+)\s*\]$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex KrcLine = new(@"^\[(\d+),(\d+)\](.*)$", RegexOptions.Compiled);
        private static readonly Regex KrcWord = new(@"<(\d+),(\d+),\d+>([^<]*)", RegexOptions.Compiled);

        public override string Name => "Kugou";
        protected override string CachePrefix => "kugou";

        protected override async Task<LyricsResult> FetchInternalAsync(string title, string artist, string album, long durationMs)
        {
            string kw = $"{Clean(title)} {PrimaryArtist(artist)}".Trim();
            string searchUrl = $"https://ioscdn.kugou.com/api/v3/search/song?keyword={Uri.EscapeDataString(kw)}&page=1&pagesize=20&showtype=10&plat=2&version=7910&tag=1&correct=1&privilege=1&sver=5";

            using var searchResp = await SharedHttp.GetAsync(searchUrl);
            string searchBody = await searchResp.Content.ReadAsStringAsync();
            if (!searchResp.IsSuccessStatusCode)
            {
                LogUnexpectedResponse(searchUrl, (int)searchResp.StatusCode, searchBody);
                return new LyricsResult();
            }

            string bestHash = "";
            long bestAlbumAudioId = 0;
            long bestDurMs = durationMs;
            int bestScore = -1;

            try
            {
                using var doc = JsonDocument.Parse(searchBody);
                if (!doc.RootElement.TryGetProperty("data", out var dataEl) ||
                    !dataEl.TryGetProperty("info", out var infoEl) ||
                    infoEl.ValueKind != JsonValueKind.Array)
                {
                    LogUnexpectedResponse(searchUrl, (int)searchResp.StatusCode, searchBody);
                    return new LyricsResult();
                }

                foreach (var item in infoEl.EnumerateArray())
                {
                    string hash = item.TryGetProperty("hash", out var hEl) ? hEl.GetString() ?? "" : "";
                    if (string.IsNullOrEmpty(hash)) continue;

                    string gotTitle = item.TryGetProperty("songname", out var tEl) ? tEl.GetString() ?? "" : "";
                    string gotArtist = item.TryGetProperty("singername", out var aEl) ? aEl.GetString() ?? "" : "";
                    long gotDurMs = item.TryGetProperty("duration", out var dEl) && dEl.ValueKind == JsonValueKind.Number
                        ? dEl.GetInt64() * 1000L : 0;
                    long aaId = item.TryGetProperty("album_audio_id", out var aaEl) && aaEl.ValueKind == JsonValueKind.Number
                        ? aaEl.GetInt64() : 0;

                    int sc = Score(title, artist, durationMs, gotTitle, gotArtist, gotDurMs);
                    if (sc > bestScore)
                    {
                        bestScore = sc;
                        bestHash = hash;
                        bestAlbumAudioId = aaId;
                        if (gotDurMs > 0) bestDurMs = gotDurMs;
                    }
                }
            }
            catch
            {
                LogUnexpectedResponse(searchUrl, (int)searchResp.StatusCode, searchBody);
                return new LyricsResult();
            }

            if (string.IsNullOrEmpty(bestHash) || bestScore < 60)
                return new LyricsResult();

            string krcSearchUrl = $"https://krcs.kugou.com/search?ver=1&man=no&client=pc&keyword={Uri.EscapeDataString(kw)}&duration={bestDurMs}&hash={Uri.EscapeDataString(bestHash)}&album_audio_id={bestAlbumAudioId}&lrctxt=1";
            using var krcSearchResp = await SharedHttp.GetAsync(krcSearchUrl);
            string krcSearchBody = await krcSearchResp.Content.ReadAsStringAsync();
            if (!krcSearchResp.IsSuccessStatusCode)
            {
                LogUnexpectedResponse(krcSearchUrl, (int)krcSearchResp.StatusCode, krcSearchBody);
                return new LyricsResult();
            }

            string candId = "";
            string accessKey = "";

            try
            {
                using var doc = JsonDocument.Parse(krcSearchBody);
                if (!doc.RootElement.TryGetProperty("candidates", out var cands) ||
                    cands.ValueKind != JsonValueKind.Array ||
                    cands.GetArrayLength() == 0)
                {
                    return new LyricsResult();
                }

                var first = cands[0];
                candId = first.TryGetProperty("id", out var idEl) ? idEl.ToString() : "";
                accessKey = first.TryGetProperty("accesskey", out var akEl) ? akEl.GetString() ?? "" : "";
            }
            catch
            {
                LogUnexpectedResponse(krcSearchUrl, (int)krcSearchResp.StatusCode, krcSearchBody);
                return new LyricsResult();
            }

            if (string.IsNullOrEmpty(candId) || string.IsNullOrEmpty(accessKey))
                return new LyricsResult();

            string dlUrl = $"https://lyrics.kugou.com/download?ver=1&client=pc&id={Uri.EscapeDataString(candId)}&accesskey={Uri.EscapeDataString(accessKey)}&fmt=krc&charset=utf8";
            using var dlResp = await SharedHttp.GetAsync(dlUrl);
            string dlBody = await dlResp.Content.ReadAsStringAsync();
            if (!dlResp.IsSuccessStatusCode)
            {
                LogUnexpectedResponse(dlUrl, (int)dlResp.StatusCode, dlBody);
                return new LyricsResult();
            }

            try
            {
                using var doc = JsonDocument.Parse(dlBody);
                if (!doc.RootElement.TryGetProperty("content", out var contentEl) ||
                    contentEl.ValueKind != JsonValueKind.String)
                {
                    LogUnexpectedResponse(dlUrl, (int)dlResp.StatusCode, dlBody);
                    return new LyricsResult();
                }

                string b64 = contentEl.GetString() ?? "";
                if (string.IsNullOrWhiteSpace(b64))
                    return new LyricsResult();

                string krcText = DecodeKrcBase64(b64);
                var lines = ParseKrc(krcText);
                if (lines.Count > 0)
                    return new LyricsResult { IsSynced = true, Lines = lines, Source = Name };
            }
            catch
            {
                LogUnexpectedResponse(dlUrl, (int)dlResp.StatusCode, dlBody);
            }

            return new LyricsResult();
        }

        public async Task<bool> ProbeAsync()
        {
            try
            {
                string url = "https://ioscdn.kugou.com/api/v3/search/song?keyword=%E6%99%B4%E5%A4%A9&page=1&pagesize=3&showtype=10&plat=2&version=7910&tag=1&correct=1&privilege=1&sver=5";
                using var resp = await SharedHttp.GetAsync(url);
                if (!resp.IsSuccessStatusCode) return false;
                string body = await resp.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(body);
                return doc.RootElement.TryGetProperty("data", out var dataEl) &&
                       dataEl.TryGetProperty("info", out var infoEl) &&
                       infoEl.ValueKind == JsonValueKind.Array &&
                       infoEl.GetArrayLength() > 0;
            }
            catch
            {
                return false;
            }
        }

        public static string DecodeKrcBase64(string base64)
        {
            byte[] raw = Convert.FromBase64String(base64.Trim());
            if (raw.Length < 8) return string.Empty;

            // 驗 krc1 magic (前 4 bytes)
            if (raw[0] != 'k' || raw[1] != 'r' || raw[2] != 'c' || raw[3] != '1')
                return string.Empty;

            // 讀 offset 4 的小端 int32 長度
            int payloadLen = BitConverter.ToInt32(raw, 4);
            byte[] payload;
            if (payloadLen > 0 && 8 + payloadLen <= raw.Length)
            {
                payload = new byte[payloadLen];
                Array.Copy(raw, 8, payload, 0, payloadLen);
            }
            else
            {
                // 相容部分無長度欄位的標準 krc1（magic 後直接接 XOR + zlib）
                payload = new byte[raw.Length - 4];
                Array.Copy(raw, 4, payload, 0, payload.Length);
            }

            for (int i = 0; i < payload.Length; i++)
                payload[i] ^= KrcKey[i % 16];

            using var input = new MemoryStream(payload);
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            zlib.CopyTo(output);
            return Encoding.UTF8.GetString(output.ToArray());
        }

        public static List<LyricLine> ParseKrc(string krcContent)
        {
            var lines = new List<LyricLine>();
            if (string.IsNullOrWhiteSpace(krcContent)) return lines;

            long globalOffset = 0;
            var rawLines = krcContent.Split('\n');

            foreach (var raw in rawLines)
            {
                var om = OffsetTag.Match(raw.Trim());
                if (om.Success && long.TryParse(om.Groups[1].Value, out long off))
                {
                    globalOffset = off;
                    break;
                }
            }

            foreach (var raw in rawLines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] != '[') continue;

                var lm = KrcLine.Match(line);
                if (!lm.Success) continue;

                if (!long.TryParse(lm.Groups[1].Value, out long rawStart)) continue;
                long lineStart = Math.Max(0, rawStart + globalOffset);
                string body = lm.Groups[3].Value;

                var words = new List<LyricWord>();
                foreach (Match wm in KrcWord.Matches(body))
                {
                    if (!long.TryParse(wm.Groups[1].Value, out long relStart)) continue;
                    if (!long.TryParse(wm.Groups[2].Value, out long wDur)) continue;
                    string txt = wm.Groups[3].Value;
                    if (txt.Length == 0) continue;

                    long wStart = lineStart + relStart;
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
