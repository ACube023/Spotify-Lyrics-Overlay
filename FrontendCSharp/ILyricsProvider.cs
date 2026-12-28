using System.Threading.Tasks;

namespace SpotifyLyricsIsland
{
    public interface ILyricsProvider
    {
        string Name { get; }
        Task<LyricsResult> GetLyricsAsync(string title, string artist, string album, long durationMs);
    }
}
