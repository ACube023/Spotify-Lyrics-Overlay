using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace SpotifyLyricsIsland
{
    public sealed class CredentialBroker
    {
        private sealed class StoredCreds
        {
            public string NeteaseCookie { get; set; } = "";
            public string QqCookie { get; set; } = "";
            public DateTime NeteaseSavedAt { get; set; } = DateTime.MinValue;
            public DateTime QqSavedAt { get; set; } = DateTime.MinValue;
        }

        private static readonly HttpClient Http = CreateClient();
        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly string _path;
        private StoredCreds _creds = new();

        public CredentialBroker(string path)
        {
            _path = path;
            Load();
        }

        private static HttpClient CreateClient()
        {
            var handler = new SocketsHttpHandler
            {
                AutomaticDecompression = DecompressionMethods.All,
                UseCookies = false
            };
            var c = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
            c.DefaultRequestHeaders.UserAgent.ParseAdd(
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
            return c;
        }

        public async Task<string> GetNeteaseCookieAsync(bool forceRefresh = false)
        {
            if (!forceRefresh && _creds.NeteaseCookie.Length > 0 &&
                _creds.NeteaseSavedAt >= DateTime.UtcNow.AddDays(-20))
                return _creds.NeteaseCookie;

            await _gate.WaitAsync();
            try
            {
                if (!forceRefresh && _creds.NeteaseCookie.Length > 0 &&
                    _creds.NeteaseSavedAt >= DateTime.UtcNow.AddDays(-20))
                    return _creds.NeteaseCookie;

                string deviceId = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
                string payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(
                    $"{{\"os\":\"pc\",\"deviceId\":\"{deviceId}\"}}"));

                var req = new HttpRequestMessage(HttpMethod.Post, "https://music.163.com/api/register/anonimous")
                {
                    Content = new FormUrlEncodedContent(new Dictionary<string, string>
                    {
                        ["username"] = $"{deviceId} {payload}"
                    })
                };
                req.Headers.Referrer = new Uri("https://music.163.com/");

                using var resp = await Http.SendAsync(req);
                if (!resp.IsSuccessStatusCode) return _creds.NeteaseCookie;

                if (resp.Headers.TryGetValues("Set-Cookie", out var vals))
                {
                    var parts = vals.Select(v => v.Split(';')[0].Trim())
                        .Where(c => c.StartsWith("MUSIC_A=") || c.StartsWith("__csrf=") || c.StartsWith("NMTID="))
                        .ToList();
                    if (parts.Count > 0)
                    {
                        _creds.NeteaseCookie = string.Join("; ", parts);
                        _creds.NeteaseSavedAt = DateTime.UtcNow;
                        Persist();
                    }
                }
                return _creds.NeteaseCookie;
            }
            catch
            {
                return _creds.NeteaseCookie;
            }
            finally
            {
                _gate.Release();
            }
        }

        public void InvalidateNetease()
        {
            _creds.NeteaseCookie = "";
            _creds.NeteaseSavedAt = DateTime.MinValue;
            Persist();
        }

        public async Task<string> GetQqCookieAsync(bool forceRefresh = false)
        {
            if (!forceRefresh && _creds.QqCookie.Length > 0 &&
                _creds.QqSavedAt >= DateTime.UtcNow.AddDays(-20))
                return _creds.QqCookie;

            await _gate.WaitAsync();
            try
            {
                if (!forceRefresh && _creds.QqCookie.Length > 0 &&
                    _creds.QqSavedAt >= DateTime.UtcNow.AddDays(-20))
                    return _creds.QqCookie;

                var req = new HttpRequestMessage(HttpMethod.Get, "https://y.qq.com/");
                using var resp = await Http.SendAsync(req);
                if (!resp.IsSuccessStatusCode) return _creds.QqCookie;

                string html = await resp.Content.ReadAsStringAsync();
                var m = Regex.Match(html, @"qm_keyst=([^;""'\s]+)");
                if (m.Success)
                {
                    _creds.QqCookie = $"qm_keyst={m.Groups[1].Value}";
                    _creds.QqSavedAt = DateTime.UtcNow;
                    Persist();
                }
                return _creds.QqCookie;
            }
            catch
            {
                return _creds.QqCookie;
            }
            finally
            {
                _gate.Release();
            }
        }

        private void Load()
        {
            try
            {
                if (!File.Exists(_path)) return;
                var loaded = JsonSerializer.Deserialize<StoredCreds>(File.ReadAllText(_path));
                if (loaded != null) _creds = loaded;
            }
            catch { }
        }

        private void Persist()
        {
            try
            {
                string? dir = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(_path, JsonSerializer.Serialize(_creds));
            }
            catch { }
        }
    }
}
