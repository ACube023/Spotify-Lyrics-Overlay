using System.Threading.Tasks;

namespace SpotifyLyricsIsland
{
    public sealed class LrclibProvider : ILyricsProvider
    {
        private readonly LrclibService _inner = new();
        public string Name => "LRCLIB";

        public async Task<LyricsResult> GetLyricsAsync(string title, string artist, string album, long durationMs)
        {
            var r = await _inner.GetLyricsAsync(title, artist, album, durationMs);
            r.Source = Name;
            return r;
        }
        public async Task<bool> ProbeAsync()
        {
            try
            {
                var r = await _inner.GetLyricsAsync("晴天", "周杰倫", "", 269000);
                return r.Lines.Count > 0;
            }
            catch
            {
                return false;
            }
        }
    }
}
