using System.Collections.Generic;
using System.Threading.Tasks;

namespace SpotifyLyricsIsland
{
    public sealed class LyricsService
    {
        private readonly LrclibProvider _lrclib = new();
        private readonly MusixmatchService _mxm;

        public LyricsService(AppSettings settings) => _mxm = new MusixmatchService(settings);

        private List<ILyricsProvider> Order(LyricsProviderPreference p) => p switch
        {
            LyricsProviderPreference.MusixmatchFirst => new List<ILyricsProvider> { _mxm, _lrclib },
            LyricsProviderPreference.LrclibOnly => new List<ILyricsProvider> { _lrclib },
            LyricsProviderPreference.MusixmatchOnly => new List<ILyricsProvider> { _mxm },
            _ => new List<ILyricsProvider> { _lrclib, _mxm }
        };

        // 依序嘗試；第一個「同步歌詞」直接勝出。
        // 只有純文字時先記著繼續找，找到同步的就換掉；都沒有才回傳純文字。
        public async Task<LyricsResult> GetLyricsAsync(
            string title, string artist, string album, long durationMs, LyricsProviderPreference pref)
        {
            LyricsResult plain = new();

            foreach (var provider in Order(pref))
            {
                var r = await provider.GetLyricsAsync(title, artist, album, durationMs);
                if (r.Lines.Count == 0) continue;

                if (r.IsSynced)
                {
                    r.Source = provider.Name;
                    return r;
                }

                if (plain.Lines.Count == 0)
                {
                    plain = r;
                    plain.Source = provider.Name;
                }
            }

            return plain;
        }
    }
}
