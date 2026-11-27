using System;
using System.Net.Http;

namespace TizenHueSync.Capture
{
    public enum TvPowerState
    {
        Unknown,
        On,
        Standby
    }

    /// <summary>
    /// Queries Samsung local REST API (http://127.0.0.1:8001/api/v2/) with a 1-second cache.
    /// Fails open (treats Unknown as On) so sandbox/API hiccups never silence active TV capture.
    /// </summary>
    public sealed class TvPowerMonitor
    {
        public const string DefaultUrl = "http://127.0.0.1:8001/api/v2/";

        private readonly string _url;
        private readonly Func<long> _clockMs;
        private readonly int _cacheTtlMs;
        private long _lastProbeMs = -10000;
        private TvPowerState _cached = TvPowerState.On;

        public TvPowerMonitor(
            string url = DefaultUrl,
            int cacheTtlMs = 1000,
            Func<long>? clockMs = null)
        {
            _url = url;
            _cacheTtlMs = Math.Max(200, cacheTtlMs);
            _clockMs = clockMs ?? (() => Environment.TickCount64);
        }

        public TvPowerState GetPowerState()
        {
            long now = _clockMs();
            if ((now - _lastProbeMs) < _cacheTtlMs)
            {
                return _cached;
            }
            _lastProbeMs = now;
            _cached = QueryOnce(_url);
            return _cached;
        }

        public static TvPowerState QueryOnce(string url, int timeoutSeconds = 2)
        {
            if (string.IsNullOrEmpty(url)) return TvPowerState.On;
            try
            {
                using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(timeoutSeconds) };
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.ConnectionClose = true;

                using var resp = client.SendAsync(req, HttpCompletionOption.ResponseContentRead).GetAwaiter().GetResult();
                if (!resp.IsSuccessStatusCode) return TvPowerState.On;

                string body = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult() ?? string.Empty;
                return ParsePowerState(body);
            }
            catch
            {
                // Fail-open per RitwickVerma/TizenAmbilight: unreachable loopback assumes TV is ON.
                return TvPowerState.On;
            }
        }

        public static TvPowerState ParsePowerState(string json)
        {
            string? val = ExtractStringValue(json, "PowerState");
            if (string.Equals(val, "standby", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(val, "off", StringComparison.OrdinalIgnoreCase))
            {
                return TvPowerState.Standby;
            }
            return TvPowerState.On;
        }

        public static string? ExtractStringValue(string json, string key)
        {
            if (string.IsNullOrEmpty(json)) return null;
            string needle = "\"" + key + "\"";
            int at = json.IndexOf(needle, StringComparison.Ordinal);
            if (at < 0) return null;

            int colon = json.IndexOf(':', at + needle.Length);
            if (colon < 0) return null;

            int i = colon + 1;
            while (i < json.Length && char.IsWhiteSpace(json[i])) i++;
            if (i >= json.Length || json[i] != '"') return null;

            int open = i;
            int close = json.IndexOf('"', open + 1);
            if (close < 0) return null;
            return json.Substring(open + 1, close - open - 1);
        }
    }
}
