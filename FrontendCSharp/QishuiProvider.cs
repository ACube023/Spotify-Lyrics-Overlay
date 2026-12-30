using System;
using System.Threading.Tasks;

namespace SpotifyLyricsIsland
{
    public sealed class QishuiProvider : LyricsProviderBase, IDisposable
    {
        private readonly QishuiService _service;

        public override string Name => "Qishui";
        protected override string CachePrefix => "qishui";

        public QishuiProvider(AppSettings settings, QishuiServiceInstaller? installer = null)
            => _service = new QishuiService(settings, installer);

        public Task<bool> ProbeAsync() => _service.ProbeAsync();

        protected override async Task<LyricsResult> FetchInternalAsync(string title, string artist, string album, long durationMs)
        {
            if (!await _service.EnsureRunningAsync())
                return new LyricsResult();

            string kw = $"{Clean(title)} {PrimaryArtist(artist)}".Trim();
            var tracks = await _service.SearchAsync(kw);
            if (tracks.Count == 0)
                return new LyricsResult();

            QishuiTrack? best = null;
            int bestScore = -1;
            foreach (var t in tracks)
            {
                int sc = Score(title, artist, durationMs, t.Title, t.Artist, 0);
                if (sc > bestScore)
                {
                    bestScore = sc;
                    best = t;
                }
            }

            if (best == null || bestScore < 60)
                return new LyricsResult();

            var lines = await _service.FetchLyricAsync(best.TrackId);
            if (lines.Count == 0)
                return new LyricsResult();

            return new LyricsResult
            {
                IsSynced = true,
                Lines = lines,
                Source = Name
            };
        }

        public void Dispose() => _service.Dispose();
    }
}
