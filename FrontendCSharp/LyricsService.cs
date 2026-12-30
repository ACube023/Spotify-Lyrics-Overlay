using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace SpotifyLyricsIsland
{
    public sealed class LyricsService : IDisposable
    {
        private static readonly string CacheRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SpotifyLyricsIsland", "cache");

        private static readonly Dictionary<string, int> BaseOffsets = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Qishui"] = 25,
            ["NetEase"] = 40,
            ["Kugou"] = 55,
            ["QQ Music"] = 65,
            ["Musixmatch"] = 50,
            ["LRCLIB"] = 0
        };

        private readonly AppSettings _settings;
        private readonly SourceHealthRegistry _health;
        private readonly CredentialBroker _credentials;
        private readonly QishuiServiceInstaller _qishuiInstaller;

        private readonly LrclibProvider _s1Lrclib = new();
        private readonly MusixmatchService _s2Mxm;
        private readonly NeteaseProvider _s3Netease;
        private readonly QqMusicProvider _s4Qq;
        private readonly KugouProvider _s5Kugou = new();
        private readonly QishuiProvider _s6Qishui;

        private readonly Dictionary<string, ILyricsProvider> _byName;

        public bool IsInitialized { get; private set; }
        public bool HasAnyHealthySource { get; private set; } = true;
        public QishuiServiceInstaller QishuiInstaller => _qishuiInstaller;

        public LyricsService(AppSettings settings)
        {
            _settings = settings;
            _health = new SourceHealthRegistry(Path.Combine(CacheRoot, "source-stats.json"));
            _credentials = new CredentialBroker(Path.Combine(CacheRoot, "credentials.json"));
            _qishuiInstaller = new QishuiServiceInstaller();

            _s2Mxm = new MusixmatchService(settings);
            _s3Netease = new NeteaseProvider(settings, _credentials);
            _s4Qq = new QqMusicProvider(settings, _credentials);
            _s6Qishui = new QishuiProvider(settings, _qishuiInstaller);

            _byName = new Dictionary<string, ILyricsProvider>(StringComparer.OrdinalIgnoreCase)
            {
                [_s1Lrclib.Name] = _s1Lrclib,
                [_s2Mxm.Name] = _s2Mxm,
                [_s3Netease.Name] = _s3Netease,
                [_s4Qq.Name] = _s4Qq,
                [_s5Kugou.Name] = _s5Kugou,
                [_s6Qishui.Name] = _s6Qishui
            };
        }

        public int GetOffsetForSource(string? source)
        {
            if (string.IsNullOrWhiteSpace(source)) return 0;
            int baseOff = BaseOffsets.TryGetValue(source, out var b) ? b : 0;
            int learned = _settings.SourceOffsets != null && _settings.SourceOffsets.TryGetValue(source, out var l) ? l : 0;
            return baseOff + learned;
        }

        public async Task InitializeAsync(IProgress<string>? progress = null)
        {
            try
            {
                progress?.Report(_settings.Language == "en" ? "Connecting to lyric sources…" : "正在連線歌詞來源…");

                var neteaseTask = string.IsNullOrWhiteSpace(_settings.NeteaseCookie)
                    ? _credentials.GetNeteaseCookieAsync()
                    : Task.FromResult(_settings.NeteaseCookie);

                var qishuiTask = _settings.QishuiAutoStart
                    ? _qishuiInstaller.EnsureInstalledAndRunningAsync(
                        _settings.QishuiServicePath,
                        _settings.AutoInstallQishui,
                        progress)
                    : Task.FromResult(false);

                await Task.WhenAll(neteaseTask, qishuiTask);
                await ProbeAllAsync();
                IsInitialized = true;
            }
            catch
            {
                IsInitialized = true;
            }
        }

        public async Task ProbeAllAsync()
        {
            _health.ResetAllCooldowns();

            var probes = new (string Source, Func<Task<(bool Ok, bool WordTiming)>> Run)[]
            {
                (_s3Netease.Name, () => _s3Netease.ProbeAsync()),
                (_s4Qq.Name, async () => (await _s4Qq.ProbeAsync(), false)),
                (_s5Kugou.Name, async () => (await _s5Kugou.ProbeAsync(), false)),
                (_s6Qishui.Name, async () => (await _s6Qishui.ProbeAsync(), false)),
                (_s2Mxm.Name, async () => (await _s2Mxm.ProbeAsync(), false)),
                (_s1Lrclib.Name, async () => (await _s1Lrclib.ProbeAsync(), false))
            };

            int okCount = 0;
            await Parallel.ForEachAsync(probes, new ParallelOptions { MaxDegreeOfParallelism = 6 }, async (p, _) =>
            {
                var sw = Stopwatch.StartNew();
                bool ok = false;
                bool wordTiming = false;
                try
                {
                    (ok, wordTiming) = await p.Run();
                }
                catch { }
                sw.Stop();

                if (ok)
                {
                    System.Threading.Interlocked.Increment(ref okCount);
                    _health.RecordSuccess(p.Source, sw.Elapsed.TotalMilliseconds, wordTiming);
                }
                else
                {
                    _health.RecordFailure(p.Source);
                }
            });

            HasAnyHealthySource = okCount > 0;
        }

        private List<ILyricsProvider> BuildOrderedProviders(LyricsProviderPreference pref)
        {
            var disabled = new HashSet<string>(
                _settings.DisabledSources ?? new List<string>(),
                StringComparer.OrdinalIgnoreCase);

            var userOrder = (_settings.SourceOrder != null && _settings.SourceOrder.Count > 0)
                ? _settings.SourceOrder
                : AppSettings.DefaultSourceOrder();

            var enabledInUserOrder = userOrder
                .Where(name => _byName.ContainsKey(name) && !disabled.Contains(name))
                .ToList();

            // 補上任何未出現在清單中的未禁用來源
            foreach (var name in _byName.Keys)
            {
                if (!disabled.Contains(name) && !enabledInUserOrder.Any(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase)))
                    enabledInUserOrder.Add(name);
            }

            if (enabledInUserOrder.Count == 0)
                return new List<ILyricsProvider>();

            // 嚴格遵循使用者拖曳排列的順序；冷卻中的來源在 GetLyricsAsync 中會自動跳過，
            // 若全部都在冷卻期則仍保留讓程式能嘗試取詞。
            return enabledInUserOrder.Select(n => _byName[n]).ToList();
        }

        // 三階優先：逐字同步 > 行同步 > 純文字。逐字命中立刻回傳，不再打後續來源。
        public async Task<LyricsResult> GetLyricsAsync(
            string title, string artist, string album, long durationMs, LyricsProviderPreference pref)
        {
            LyricsResult synced = new();
            LyricsResult plain = new();

            var providers = BuildOrderedProviders(pref);
            if (providers.Count == 0)
                return new LyricsResult();

            bool anyNotInCooldown = providers.Any(p => _health.IsAvailable(p.Name));

            foreach (var provider in providers)
            {
                if (anyNotInCooldown && !_health.IsAvailable(provider.Name))
                    continue;

                var sw = Stopwatch.StartNew();
                try
                {
                    var r = await provider.GetLyricsAsync(title, artist, album, durationMs);
                    sw.Stop();

                    if (r.Lines.Count == 0)
                    {
                        _health.RecordFailure(provider.Name);
                        continue;
                    }

                    // 所有來源統一清洗（去除版權聲明、詞曲製作名單、多餘標記）並正規化為 LRCLIB 一致格式
                    LyricsProviderBase.Normalize(r, durationMs);
                    if (r.Lines.Count == 0)
                    {
                        _health.RecordFailure(provider.Name);
                        continue;
                    }

                    r.Source = provider.Name;
                    _health.RecordSuccess(provider.Name, sw.Elapsed.TotalMilliseconds, r.HasWordTiming);

                    if (r.HasWordTiming)
                        return r;

                    if (r.IsSynced)
                    {
                        if (synced.Lines.Count == 0)
                            synced = r;
                        continue;
                    }

                    if (plain.Lines.Count == 0)
                        plain = r;
                }
                catch
                {
                    sw.Stop();
                    _health.RecordFailure(provider.Name);
                }
            }

            return synced.Lines.Count > 0 ? synced : plain;
        }

        public void Dispose()
        {
            _s6Qishui.Dispose();
            _qishuiInstaller.Dispose();
        }
    }
}
