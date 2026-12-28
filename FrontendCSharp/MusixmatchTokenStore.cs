using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace SpotifyLyricsIsland
{
    internal sealed class MusixmatchTokenStore
    {
        private static readonly string FilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SpotifyLyricsIsland", "mxm_token.bin");

        public static bool IsDegenerate(string? t)
            => string.IsNullOrEmpty(t) || t.Trim().Length == 0 || t.Distinct().Count() == 1;

        public string? Load(string host, string appId)
        {
            try
            {
                if (!File.Exists(FilePath)) return null;
                var raw = ProtectedData.Unprotect(File.ReadAllBytes(FilePath), null, DataProtectionScope.CurrentUser);
                var parts = Encoding.UTF8.GetString(raw).Split('|');
                if (parts.Length != 3 || parts[0] != host || parts[1] != appId) return null;
                return IsDegenerate(parts[2]) ? null : parts[2];
            }
            catch { return null; }
        }

        public void Save(string host, string appId, string token)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                var bytes = Encoding.UTF8.GetBytes($"{host}|{appId}|{token}");
                File.WriteAllBytes(FilePath, ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser));
            }
            catch { }
        }

        public void Clear()
        {
            try { if (File.Exists(FilePath)) File.Delete(FilePath); } catch { }
        }
    }
}
