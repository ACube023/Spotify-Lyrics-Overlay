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
    }
}
