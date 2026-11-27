using System;
using System.Collections.Generic;
using System.Threading;

namespace TizenHueSync.Capture
{
    /// <summary>
    /// Chain-of-Responsibility Decorator: tries primary VideoPlane backend and automatically degrades
    /// to PpiHardware backend upon init failure (rc=-95) or 3 consecutive DRM blocks (rc=-4).
    /// Probes primary recovery every 2 seconds while running on fallback.
    /// </summary>
    public sealed class FallbackCaptureBackend : ICaptureBackend
    {
        private const int DrmTriggerStreak = 3;
        private const long RecoveryProbeIntervalMs = 2000;

        private readonly ICaptureBackend _primary;
        private readonly ICaptureBackend _fallback;
        private readonly Action<string> _log;
        private readonly Func<long> _clockMs;

        private bool _primaryUnavailable;
        private bool _usingFallback;
        private int _consecutiveDrmCount;
        private long _lastProbeMs;

        public FallbackCaptureBackend(
            ICaptureBackend primary,
            ICaptureBackend fallback,
            Action<string> log,
            Func<long>? clockMs = null)
        {
            _primary = primary;
            _fallback = fallback;
            _log = log;
            _clockMs = clockMs ?? (() => Environment.TickCount64);
        }

        public string Name => "hybrid_auto";
        public string ActiveBackendName => _usingFallback ? _fallback.ActiveBackendName : _primary.ActiveBackendName;
        public int RecommendedCycleDelayMs => _usingFallback ? _fallback.RecommendedCycleDelayMs : _primary.RecommendedCycleDelayMs;

        public bool Initialize(out string? error)
        {
            if (_primary.Initialize(out string? primaryErr))
            {
                _primaryUnavailable = false;
                _usingFallback = false;
                error = null;
                return true;
            }

            _primaryUnavailable = true;
            _usingFallback = true;
            _log($"[HybridAuto] Primary '{_primary.Name}' unavailable ({primaryErr}); engaging fallback '{_fallback.Name}'");
            return _fallback.Initialize(out error);
        }

        public CaptureBatchResult Capture(IReadOnlyList<NormalizedSamplePoint> points, CancellationToken token)
        {
            if (_usingFallback)
            {
                long now = _clockMs();
                if (!_primaryUnavailable && (now - _lastProbeMs) >= RecoveryProbeIntervalMs)
                {
                    _lastProbeMs = now;
                    var probe = _primary.Capture(points, token);
                    if (probe.Success && probe.ReturnCode == 0)
                    {
                        _usingFallback = false;
                        _consecutiveDrmCount = 0;
                        _log($"[HybridAuto] Recovered back to primary '{_primary.Name}'");
                        return probe;
                    }
                }
                return _fallback.Capture(points, token);
            }

            var res = _primary.Capture(points, token);
            if (res.Success && res.ReturnCode == 0)
            {
                _consecutiveDrmCount = 0;
                return res;
            }

            if (res.ReturnCode == -95)
            {
                _primaryUnavailable = true;
                _usingFallback = true;
                _log($"[HybridAuto] Primary '{_primary.Name}' returned rc=-95; switching to '{_fallback.Name}'");
                return _fallback.Capture(points, token);
            }

            if (res.ReturnCode == -4)
            {
                _consecutiveDrmCount++;
                if (_consecutiveDrmCount >= DrmTriggerStreak)
                {
                    _usingFallback = true;
                    _lastProbeMs = _clockMs();
                    _log($"[HybridAuto] DRM copy-protection rc=-4 x{_consecutiveDrmCount}; degrading to '{_fallback.Name}'");
                    return _fallback.Capture(points, token);
                }
            }

            return res;
        }

        public void Dispose()
        {
            _primary.Dispose();
            _fallback.Dispose();
        }
    }
}
