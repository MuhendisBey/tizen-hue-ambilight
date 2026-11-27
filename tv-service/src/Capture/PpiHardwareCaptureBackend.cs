using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace TizenHueSync.Capture
{
    /// <summary>
    /// Active v1.0 hardware PPI capture backend using libvideoenhance.so (2-slot pipelining, ~20ms settle).
    /// Works with standard Samsung public developer/distributor certificates and under DRM.
    /// </summary>
    public sealed class PpiHardwareCaptureBackend : ICaptureBackend
    {
        private readonly LibVideoEnhance _native = new LibVideoEnhance();
        private readonly Action<string> _log;
        private VEPPIRgbMeasureInfo _hwInfo;
        private bool _initialized;
        private Rgb10Sample[] _lastValidSamples = Array.Empty<Rgb10Sample>();

        public PpiHardwareCaptureBackend(Action<string> log)
        {
            _log = log;
        }

        public string Name => "ppi_hw";
        public string ActiveBackendName => "ppi_hw";
        public int RecommendedCycleDelayMs => 0; // Hardware settle delay already paces the loop.

        public bool Initialize(out string? error)
        {
            if (_initialized)
            {
                error = null;
                return true;
            }

            if (!_native.TryLoad(out error))
            {
                return false;
            }

            int rc = _native.GetCondition(out _hwInfo);
            if (rc != 0 || _hwInfo.measureBlockCnt < 1 || _hwInfo.measureFullWidth < 1 || _hwInfo.measureFullHeight < 1)
            {
                error = $"Invalid PPI hardware condition: rc={rc}, blocks={_hwInfo.measureBlockCnt}, full={_hwInfo.measureFullWidth}x{_hwInfo.measureFullHeight}";
                return false;
            }

            _log($"[PpiHw] Ready: blocks={_hwInfo.measureBlockCnt}, blockSize={_hwInfo.measureBlockWidth}x{_hwInfo.measureBlockHeight}, full={_hwInfo.measureFullWidth}x{_hwInfo.measureFullHeight}, delay={_hwInfo.measureDelay}ms");
            _initialized = true;
            error = null;
            return true;
        }

        public CaptureBatchResult Capture(IReadOnlyList<NormalizedSamplePoint> points, CancellationToken token)
        {
            if (!_initialized && !Initialize(out string? initErr))
            {
                return new CaptureBatchResult
                {
                    Success = false,
                    ReturnCode = -95,
                    ActiveBackendName = ActiveBackendName,
                    ErrorMessage = initErr ?? "ppi_hw not initialized"
                };
            }

            int totalPoints = points.Count;
            if (totalPoints == 0)
            {
                return new CaptureBatchResult
                {
                    Success = true,
                    ReturnCode = 0,
                    ActiveBackendName = ActiveBackendName,
                    Samples = Array.Empty<Rgb10Sample>()
                };
            }

            if (_lastValidSamples.Length != totalPoints)
            {
                _lastValidSamples = new Rgb10Sample[totalPoints];
            }

            int fullW = _hwInfo.measureFullWidth;
            int fullH = _hwInfo.measureFullHeight;
            int blockW = Math.Max(1, _hwInfo.measureBlockWidth);
            int blockH = Math.Max(1, _hwInfo.measureBlockHeight);
            int slots = Math.Max(1, _hwInfo.measureBlockCnt);
            int delayMs = _hwInfo.measureDelay > 0 ? _hwInfo.measureDelay : 20;

            var coords = new (int x, int y)[totalPoints];
            for (int i = 0; i < totalPoints; i++)
            {
                int px = (int)Math.Round(points[i].X * fullW) - (blockW / 2);
                int py = (int)Math.Round(points[i].Y * fullH) - (blockH / 2);
                coords[i] = (
                    Math.Clamp(px, 0, Math.Max(0, fullW - blockW)),
                    Math.Clamp(py, 0, Math.Max(0, fullH - blockH))
                );
            }

            int numBatches = (totalPoints + slots - 1) / slots;
            var sw = Stopwatch.StartNew();

            // Prime batch 0
            int firstSize = Math.Min(slots, totalPoints);
            for (int slot = 0; slot < firstSize; slot++)
            {
                _native.SetPosition(slot, coords[slot].x, coords[slot].y);
            }
            if (delayMs > 0 && !token.IsCancellationRequested)
            {
                Thread.Sleep(delayMs);
            }

            int lastBadRc = 0;
            for (int batch = 0; batch < numBatches; batch++)
            {
                if (token.IsCancellationRequested) break;

                int start = batch * slots;
                int count = Math.Min(slots, totalPoints - start);

                for (int slot = 0; slot < count; slot++)
                {
                    int rc = _native.GetPixel(slot, out VEPPIRgbMeasure rgb);
                    if (rc == 0)
                    {
                        _lastValidSamples[start + slot] = new Rgb10Sample(
                            Math.Clamp(rgb.mean_R, 0, 1023),
                            Math.Clamp(rgb.mean_G, 0, 1023),
                            Math.Clamp(rgb.mean_B, 0, 1023));
                    }
                    else
                    {
                        lastBadRc = rc;
                    }
                }

                // Pipelined arm of next batch while settling (only if more batches remain)
                if (batch + 1 < numBatches)
                {
                    int nextStart = (batch + 1) * slots;
                    int nextCount = Math.Min(slots, totalPoints - nextStart);
                    for (int slot = 0; slot < nextCount; slot++)
                    {
                        _native.SetPosition(slot, coords[nextStart + slot].x, coords[nextStart + slot].y);
                    }
                    if (delayMs > 0 && !token.IsCancellationRequested)
                    {
                        Thread.Sleep(delayMs);
                    }
                }
            }

            sw.Stop();
            var output = new Rgb10Sample[totalPoints];
            Array.Copy(_lastValidSamples, output, totalPoints);

            return new CaptureBatchResult
            {
                Success = true,
                ReturnCode = lastBadRc,
                ActiveBackendName = ActiveBackendName,
                Samples = output,
                CaptureCycleMs = (int)Math.Max(1, sw.ElapsedMilliseconds)
            };
        }

        public void Dispose()
        {
            _initialized = false;
            _native.Dispose();
        }
    }
}
