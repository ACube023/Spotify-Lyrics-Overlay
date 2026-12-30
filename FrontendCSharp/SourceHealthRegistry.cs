using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace SpotifyLyricsIsland
{
    public sealed class SourceHealthRegistry
    {
        public sealed class State
        {
            public int ConsecutiveFailures { get; set; }
            public int Score { get; set; } = 50; // 0..100
            public double P50LatencyMs { get; set; } = 800;
            public bool CanWordSync { get; set; }
            public DateTime CooldownUntil { get; set; } = DateTime.MinValue;
        }

        private readonly object _lock = new();
        private readonly Dictionary<string, State> _states = new(StringComparer.OrdinalIgnoreCase);
        private readonly string _path;

        public SourceHealthRegistry(string path)
        {
            _path = path;
            Load();
        }

        public bool IsAvailable(string source)
        {
            lock (_lock)
            {
                return !_states.TryGetValue(source, out var s) || s.CooldownUntil <= DateTime.UtcNow;
            }
        }

        public void RecordSuccess(string source, double latencyMs, bool wordTiming)
        {
            lock (_lock)
            {
                var s = GetUnsafe(source);
                s.ConsecutiveFailures = 0;
                s.CooldownUntil = DateTime.MinValue;
                s.P50LatencyMs = s.P50LatencyMs * 0.7 + Math.Max(1.0, latencyMs) * 0.3;
                s.CanWordSync |= wordTiming;
                s.Score = Math.Min(100, s.Score + 6);
                SaveUnsafe();
            }
        }

        public void RecordFailure(string source)
        {
            lock (_lock)
            {
                var s = GetUnsafe(source);
                s.ConsecutiveFailures++;
                s.Score = Math.Max(0, s.Score - 18);
                if (s.ConsecutiveFailures >= 3)
                {
                    double minutes = Math.Min(60.0, 10.0 * Math.Pow(2, s.ConsecutiveFailures - 3));
                    s.CooldownUntil = DateTime.UtcNow.AddMinutes(minutes);
                }
                SaveUnsafe();
            }
        }

        public void ResetAllCooldowns()
        {
            lock (_lock)
            {
                foreach (var s in _states.Values)
                {
                    s.ConsecutiveFailures = 0;
                    s.CooldownUntil = DateTime.MinValue;
                }
                SaveUnsafe();
            }
        }

        /// <summary>可用者依 (具逐字能力, 健康分, 低延遲) 排序</summary>
        public List<string> Rank(IEnumerable<string> sources)
        {
            lock (_lock)
            {
                return sources
                    .Where(src => !_states.TryGetValue(src, out var s) || s.CooldownUntil <= DateTime.UtcNow)
                    .OrderByDescending(src => GetUnsafe(src).CanWordSync)
                    .ThenByDescending(src => GetUnsafe(src).Score)
                    .ThenBy(src => GetUnsafe(src).P50LatencyMs)
                    .ToList();
            }
        }

        private State GetUnsafe(string source)
        {
            if (!_states.TryGetValue(source, out var st))
            {
                st = new State();
                _states[source] = st;
            }
            return st;
        }

        private void Load()
        {
            try
            {
                if (!File.Exists(_path)) return;
                string json = File.ReadAllText(_path);
                var loaded = JsonSerializer.Deserialize<Dictionary<string, State>>(json);
                if (loaded != null)
                {
                    foreach (var kv in loaded)
                        _states[kv.Key] = kv.Value;
                }
            }
            catch { }
        }

        private void SaveUnsafe()
        {
            try
            {
                string? dir = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(_path, JsonSerializer.Serialize(_states));
            }
            catch { }
        }
    }
}
