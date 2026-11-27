using System;
using System.Collections.Generic;
using System.Threading;

namespace TizenHueSync.Capture
{
    public interface INv12ZoneSampler
    {
        (int Y, int U, int V) SampleZoneYuv(VideoPlaneFrame frame, NormalizedSamplePoint point);
    }

    public interface IPqHdrToneMapper
    {
        Rgb10Sample ConvertYuvTo10BitRgb(int y, int u, int v, bool hdrPq);
    }

    /// <summary>
    /// Phase v1.5 baseline NV12 subsampled zone averager (960x540 NV12 border patches).
    /// </summary>
    public sealed class DefaultNv12ZoneSampler : INv12ZoneSampler
    {
        public (int Y, int U, int V) SampleZoneYuv(VideoPlaneFrame frame, NormalizedSamplePoint point)
        {
            if (frame.YPlane == null || frame.CPlane == null || frame.Width <= 0 || frame.Height <= 0)
            {
                return (16, 128, 128);
            }

            // PHASE-1.5 EXTENSION POINT: expand single-box subsampling to full 8% border-band
            // patch averaging with pillarbox/letterbox hysteresis (DetectActiveAreaX).
            int cx = Math.Clamp((int)Math.Round(point.X * (frame.Width - 1)), 0, frame.Width - 1);
            int cy = Math.Clamp((int)Math.Round(point.Y * (frame.Height - 1)), 0, frame.Height - 1);
            int halfW = Math.Max(4, frame.Width / 32);
            int halfH = Math.Max(4, frame.Height / 32);

            int x0 = Math.Max(0, cx - halfW);
            int x1 = Math.Min(frame.Width - 1, cx + halfW);
            int y0 = Math.Max(0, cy - halfH);
            int y1 = Math.Min(frame.Height - 1, cy + halfH);

            long sumY = 0, sumU = 0, sumV = 0, count = 0;
            const int stride = 3;

            for (int y = y0; y <= y1; y += stride)
            {
                int yRow = y * frame.YStride;
                int cRow = (y >> 1) * frame.CStride;
                for (int x = x0; x <= x1; x += stride)
                {
                    int yIdx = yRow + x;
                    int cIdx = cRow + (x & ~1);
                    if (yIdx >= frame.YPlane.Length || cIdx + 1 >= frame.CPlane.Length) continue;

                    sumY += frame.YPlane[yIdx];
                    sumU += frame.CPlane[cIdx];
                    sumV += frame.CPlane[cIdx + 1];
                    count++;
                }
            }

            if (count == 0) return (16, 128, 128);
            return ((int)(sumY / count), (int)(sumU / count), (int)(sumV / count));
        }
    }

    /// <summary>
    /// SMPTE ST 2084 (PQ) + BT.2020-to-BT.709 soft gamut tone mapper foundation.
    /// </summary>
    public sealed class PqHdrToneMapper : IPqHdrToneMapper
    {
        private readonly byte[] _pqToSdrLut = BuildPqToSdrTable(203.0);

        public Rgb10Sample ConvertYuvTo10BitRgb(int y, int u, int v, bool hdrPq)
        {
            if (!hdrPq)
            {
                int yy = Math.Max(0, y - 16);
                int uu = u - 128;
                int vv = v - 128;
                int r8 = Math.Clamp((298 * yy + 409 * vv + 128) >> 8, 0, 255);
                int g8 = Math.Clamp((298 * yy - 100 * uu - 208 * vv + 128) >> 8, 0, 255);
                int b8 = Math.Clamp((298 * yy + 516 * uu + 128) >> 8, 0, 255);
                return new Rgb10Sample(r8 << 2, g8 << 2, b8 << 2);
            }

            // BT.2020 non-constant-luminance matrix in PQ code domain + luma-scaled tone map
            double cb = u - 128.0;
            double cr = v - 128.0;
            double r0 = Math.Clamp(y + 1.4746 * cr, 0.0, 255.0);
            double g0 = Math.Clamp(y - 0.164553 * cb - 0.571353 * cr, 0.0, 255.0);
            double b0 = Math.Clamp(y + 1.8814 * cb, 0.0, 255.0);

            double l0 = 0.2627 * r0 + 0.6780 * g0 + 0.0593 * b0;
            int r, g, b;
            if (l0 <= 0.5)
            {
                int n = _pqToSdrLut[Math.Clamp((int)Math.Round(l0), 0, 255)];
                r = g = b = n;
            }
            else
            {
                double k = _pqToSdrLut[Math.Clamp((int)Math.Round(l0), 0, 255)] / l0;
                r = Math.Clamp((int)Math.Round(r0 * k), 0, 255);
                g = Math.Clamp((int)Math.Round(g0 * k), 0, 255);
                b = Math.Clamp((int)Math.Round(b0 * k), 0, 255);
            }

            // PHASE-1.5 EXTENSION POINT: add 64-bin median-luma adaptive scene gamma here.
            ApplySoftGamut2020To709(ref r, ref g, ref b);
            return new Rgb10Sample(r << 2, g << 2, b << 2);
        }

        private static void ApplySoftGamut2020To709(ref int r, ref int g, ref int b)
        {
            double rl = Math.Pow(r / 255.0, 2.4);
            double gl = Math.Pow(g / 255.0, 2.4);
            double bl = Math.Pow(b / 255.0, 2.4);

            double r7 = 1.6605 * rl - 0.5876 * gl - 0.0728 * bl;
            double g7 = -0.1246 * rl + 1.1329 * gl - 0.0083 * bl;
            double b7 = -0.0182 * rl - 0.1006 * gl + 1.1187 * bl;

            double lum = 0.2126 * r7 + 0.7152 * g7 + 0.0722 * b7;
            double t = 0.0;
            t = Math.Max(t, DesatRatio(r7, lum));
            t = Math.Max(t, DesatRatio(g7, lum));
            t = Math.Max(t, DesatRatio(b7, lum));
            t = Math.Min(1.0, t);

            r7 = Math.Clamp(r7 + (lum - r7) * t, 0.0, 1.0);
            g7 = Math.Clamp(g7 + (lum - g7) * t, 0.0, 1.0);
            b7 = Math.Clamp(b7 + (lum - b7) * t, 0.0, 1.0);

            r = Math.Clamp((int)Math.Round(255.0 * Math.Pow(r7, 1.0 / 2.4)), 0, 255);
            g = Math.Clamp((int)Math.Round(255.0 * Math.Pow(g7, 1.0 / 2.4)), 0, 255);
            b = Math.Clamp((int)Math.Round(255.0 * Math.Pow(b7, 1.0 / 2.4)), 0, 255);
        }

        private static double DesatRatio(double c, double lum)
        {
            if (c < 0.0) return (lum - c) > 1e-9 ? (-c) / (lum - c) : 1.0;
            if (c > 1.0) return (lum - c) < -1e-9 ? (c - 1.0) / (c - lum) : 1.0;
            return 0.0;
        }

        private static byte[] BuildPqToSdrTable(double refNits)
        {
            const double m1 = 2610.0 / 16384.0;
            const double m2 = 2523.0 / 4096.0 * 128.0;
            const double c1 = 3424.0 / 4096.0;
            const double c2 = 2413.0 / 4096.0 * 32.0;
            const double c3 = 2392.0 / 4096.0 * 32.0;
            var table = new byte[256];
            for (int code = 0; code < 256; code++)
            {
                double n = code / 255.0;
                double nm = Math.Pow(n, 1.0 / m2);
                double num = Math.Max(0.0, nm - c1);
                double den = c2 - c3 * nm;
                double nits = den > 1e-9 ? 10000.0 * Math.Pow(num / den, 1.0 / m1) : 0.0;
                double x = nits / refNits;
                double outp = x <= 0.0 ? 0.0 : Math.Min(255.0, 255.0 * Math.Pow(x, 1.0 / 2.4));
                table[code] = (byte)Math.Round(outp);
            }
            return table;
        }
    }

    /// <summary>
    /// Modular VideoPlane capture plugin ("Ritwick" 960x540 NV12 method) ready for Phase v1.5 activation.
    /// </summary>
    public sealed class VideoPlaneCaptureBackend : ICaptureBackend
    {
        private readonly LibVideoCapture _native = new LibVideoCapture();
        private readonly INv12ZoneSampler _sampler;
        private readonly IPqHdrToneMapper _toneMapper;
        private readonly Action<string> _log;
        private bool _initialized;

        public VideoPlaneCaptureBackend(
            Action<string> log,
            INv12ZoneSampler? sampler = null,
            IPqHdrToneMapper? toneMapper = null)
        {
            _log = log;
            _sampler = sampler ?? new DefaultNv12ZoneSampler();
            _toneMapper = toneMapper ?? new PqHdrToneMapper();
        }

        public string Name => "video_plane";
        public string ActiveBackendName => "video_plane";
        public int RecommendedCycleDelayMs => 20;

        public bool Initialize(out string? error)
        {
            if (_initialized)
            {
                error = null;
                return true;
            }

            if (!_native.TryLoad(out error))
            {
                _log($"[VideoPlane] Init unavailable: {error}");
                return false;
            }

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
                    ErrorMessage = initErr ?? "video_plane unavailable"
                };
            }

            var frame = _native.CaptureFrame();
            if (frame.ReturnCode != 0)
            {
                return new CaptureBatchResult
                {
                    Success = false,
                    ReturnCode = frame.ReturnCode,
                    ActiveBackendName = ActiveBackendName,
                    ErrorMessage = frame.Error ?? $"secvideo_api_capture_video_main rc={frame.ReturnCode}"
                };
            }

            var samples = new Rgb10Sample[points.Count];
            for (int i = 0; i < points.Count; i++)
            {
                var (y, u, v) = _sampler.SampleZoneYuv(frame, points[i]);
                samples[i] = _toneMapper.ConvertYuvTo10BitRgb(y, u, v, hdrPq: true);
            }

            return new CaptureBatchResult
            {
                Success = true,
                ReturnCode = 0,
                ActiveBackendName = ActiveBackendName,
                Samples = samples,
                CaptureCycleMs = 17
            };
        }

        public void Dispose()
        {
            _initialized = false;
            _native.Dispose();
        }
    }
}
