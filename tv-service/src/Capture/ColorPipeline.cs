using System;
using System.Collections.Generic;

namespace TizenHueSync.Capture
{
    public readonly struct Rgb8
    {
        public readonly byte R;
        public readonly byte G;
        public readonly byte B;

        public Rgb8(byte r, byte g, byte b)
        {
            R = r;
            G = g;
            B = b;
        }
    }

    public sealed class EdgeFrame
    {
        public Rgb8[] Top { get; set; } = Array.Empty<Rgb8>();
        public Rgb8[] Right { get; set; } = Array.Empty<Rgb8>();
        public Rgb8[] Bottom { get; set; } = Array.Empty<Rgb8>();
        public Rgb8[] Left { get; set; } = Array.Empty<Rgb8>();
    }

    /// <summary>
    /// 10-bit black-level crush, direct non-linear gamma curve, luminance-decoupled
    /// chroma-weighted vertical bar solver, and temporal anti-flash filter.
    /// </summary>
    public static class ColorPipeline
    {
        private const double ChromaFloor = 8.0;

        public static Rgb8 Process10BitSample(Rgb10Sample raw, int blackCrush8Bit, double gamma)
        {
            double threshold10 = Math.Clamp(blackCrush8Bit, 0, 80) * 4.0; // 8-bit floor -> 10-bit (0..1023)
            int maxChannel = Math.Max(raw.R, Math.Max(raw.G, raw.B));
            if (maxChannel <= threshold10)
            {
                return new Rgb8(0, 0, 0);
            }

            // Direct gamma (> 1.0 compresses low-end shadow noise smoothly instead of lifting it into a cliff).
            double safeGamma = Math.Clamp(gamma, 1.0, 2.8);

            byte r = ToneCurveChannel(raw.R, threshold10, safeGamma);
            byte g = ToneCurveChannel(raw.G, threshold10, safeGamma);
            byte b = ToneCurveChannel(raw.B, threshold10, safeGamma);
            return new Rgb8(r, g, b);
        }

        private static byte ToneCurveChannel(int val10, double threshold10, double gamma)
        {
            double clamped = Math.Clamp(val10, 0, 1023);
            if (clamped <= threshold10) return 0;

            double denom = 1023.0 - threshold10;
            double normalized = denom > 1.0 ? (clamped - threshold10) / denom : 0.0;
            double curved = Math.Pow(Math.Clamp(normalized, 0.0, 1.0), gamma);
            return (byte)Math.Clamp((int)Math.Round(curved * 255.0), 0, 255);
        }

        /// <summary>
        /// Collapses multiple samples along an edge by deriving hue/chromaticity from
        /// chroma-weighted samples (w_i = C_i^1.5 + 8.0) while capping total peak luminance
        /// by spatial coverage across the entire edge. Prevents a single bright hand against a
        /// dark background from flashing the full Play Bar at 100% brightness.
        /// </summary>
        public static Rgb8 CollapseChromaWeighted(IReadOnlyList<Rgb8> samples, IReadOnlyList<double>? pointWeights = null)
        {
            if (samples.Count == 0) return new Rgb8(0, 0, 0);
            if (samples.Count == 1) return samples[0];

            double sumW = 0.0, sumR = 0.0, sumG = 0.0, sumB = 0.0;
            double sumSpatialW = 0.0, sumSpatialPeak = 0.0;

            for (int i = 0; i < samples.Count; i++)
            {
                Rgb8 c = samples[i];
                int max = Math.Max(c.R, Math.Max(c.G, c.B));
                int min = Math.Min(c.R, Math.Min(c.G, c.B));
                double chroma = max - min;
                double pw = (pointWeights != null && i < pointWeights.Count) ? pointWeights[i] : 1.0;
                double w = (Math.Pow(chroma, 1.5) + ChromaFloor) * pw;

                sumW += w;
                sumR += c.R * w;
                sumG += c.G * w;
                sumB += c.B * w;

                sumSpatialW += pw;
                sumSpatialPeak += max * pw;
            }

            if (sumW <= 0.0) return new Rgb8(0, 0, 0);

            double cR = sumR / sumW;
            double cG = sumG / sumW;
            double cB = sumB / sumW;

            double spatialMeanPeak = sumSpatialW > 0.0 ? (sumSpatialPeak / sumSpatialW) : 0.0;
            double chromaPeak = Math.Max(cR, Math.Max(cG, cB));
            double targetPeak = Math.Min(chromaPeak, spatialMeanPeak * 1.15);

            if (chromaPeak > 0.0 && chromaPeak > targetPeak)
            {
                double scale = targetPeak / chromaPeak;
                cR *= scale;
                cG *= scale;
                cB *= scale;
            }

            return new Rgb8(
                (byte)Math.Clamp((int)Math.Round(cR), 0, 255),
                (byte)Math.Clamp((int)Math.Round(cG), 0, 255),
                (byte)Math.Clamp((int)Math.Round(cB), 0, 255)
            );
        }

        public static EdgeFrame BuildEdgeFrame(
            SamplePlan plan,
            IReadOnlyList<Rgb10Sample> rawSamples,
            int blackCrushThreshold,
            double gamma)
        {
            var top = new List<Rgb8>();
            var right = new List<Rgb8>();
            var bottom = new List<Rgb8>();
            var left = new List<Rgb8>();
            var leftWeights = new List<double>();
            var rightWeights = new List<double>();

            int count = Math.Min(plan.Points.Count, rawSamples.Count);
            for (int i = 0; i < count; i++)
            {
                var pt = plan.Points[i];
                Rgb8 c = Process10BitSample(rawSamples[i], blackCrushThreshold, gamma);
                switch (pt.Edge)
                {
                    case ScreenEdge.Top:
                        top.Add(c);
                        break;
                    case ScreenEdge.Right:
                        right.Add(c);
                        rightWeights.Add(pt.Weight);
                        break;
                    case ScreenEdge.Bottom:
                        bottom.Add(c);
                        break;
                    case ScreenEdge.Left:
                        left.Add(c);
                        leftWeights.Add(pt.Weight);
                        break;
                }
            }

            if (plan.CollapseVerticalBars)
            {
                return new EdgeFrame
                {
                    Top = Array.Empty<Rgb8>(),
                    Bottom = Array.Empty<Rgb8>(),
                    Left = left.Count > 0 ? new[] { CollapseChromaWeighted(left, leftWeights) } : Array.Empty<Rgb8>(),
                    Right = right.Count > 0 ? new[] { CollapseChromaWeighted(right, rightWeights) } : Array.Empty<Rgb8>()
                };
            }

            return new EdgeFrame
            {
                Top = top.ToArray(),
                Right = right.ToArray(),
                Bottom = bottom.ToArray(),
                Left = left.ToArray()
            };
        }
    }

    /// <summary>
    /// Stateful asymmetric EMA + rise slew-rate limiter per edge sample slot.
    /// Dampens single-frame brightness spikes (hand/gesture crossing a sample point)
    /// while converging smoothly on sustained scene changes.
    /// </summary>
    public sealed class EdgeTemporalFilter
    {
        private readonly struct RgbFloat
        {
            public readonly double R;
            public readonly double G;
            public readonly double B;

            public RgbFloat(double r, double g, double b)
            {
                R = r;
                G = g;
                B = b;
            }
        }

        private RgbFloat[]? _top;
        private RgbFloat[]? _right;
        private RgbFloat[]? _bottom;
        private RgbFloat[]? _left;

        public void Reset()
        {
            _top = null;
            _right = null;
            _bottom = null;
            _left = null;
        }

        public EdgeFrame Apply(EdgeFrame target, double dtMs, int smoothingMs)
        {
            double dt = Math.Clamp(dtMs, 10.0, 250.0);
            double smooth = Math.Clamp(smoothingMs, 50, 400);

            return new EdgeFrame
            {
                Top = FilterEdge(target.Top, ref _top, dt, smooth),
                Right = FilterEdge(target.Right, ref _right, dt, smooth),
                Bottom = FilterEdge(target.Bottom, ref _bottom, dt, smooth),
                Left = FilterEdge(target.Left, ref _left, dt, smooth),
            };
        }

        private static Rgb8[] FilterEdge(Rgb8[] targetEdge, ref RgbFloat[]? state, double dt, double smooth)
        {
            if (targetEdge.Length == 0)
            {
                state = Array.Empty<RgbFloat>();
                return Array.Empty<Rgb8>();
            }

            if (state == null || state.Length != targetEdge.Length)
            {
                state = new RgbFloat[targetEdge.Length];
                var initOut = new Rgb8[targetEdge.Length];
                for (int i = 0; i < targetEdge.Length; i++)
                {
                    Rgb8 c = targetEdge[i];
                    state[i] = new RgbFloat(c.R, c.G, c.B);
                    initOut[i] = c;
                }
                return initOut;
            }

            var output = new Rgb8[targetEdge.Length];
            double maxRise = Math.Max(8.0, 255.0 * (dt / Math.Max(180.0, smooth * 1.1)));

            for (int i = 0; i < targetEdge.Length; i++)
            {
                RgbFloat cur = state[i];
                Rgb8 t = targetEdge[i];

                double curPeak = Math.Max(cur.R, Math.Max(cur.G, cur.B));
                double tgtPeak = Math.Max(t.R, Math.Max(t.G, (double)t.B));
                double tau = tgtPeak > curPeak ? smooth * 0.90 : smooth * 0.60;
                double alpha = 1.0 - Math.Exp(-dt / Math.Max(20.0, tau));

                double nextR = cur.R + (t.R - cur.R) * alpha;
                double nextG = cur.G + (t.G - cur.G) * alpha;
                double nextB = cur.B + (t.B - cur.B) * alpha;

                double nextPeak = Math.Max(nextR, Math.Max(nextG, nextB));
                if (nextPeak - curPeak > maxRise && nextPeak > 0.0)
                {
                    double capScale = (curPeak + maxRise) / nextPeak;
                    nextR *= capScale;
                    nextG *= capScale;
                    nextB *= capScale;
                }

                state[i] = new RgbFloat(nextR, nextG, nextB);
                output[i] = new Rgb8(
                    (byte)Math.Clamp((int)Math.Round(nextR), 0, 255),
                    (byte)Math.Clamp((int)Math.Round(nextG), 0, 255),
                    (byte)Math.Clamp((int)Math.Round(nextB), 0, 255)
                );
            }

            return output;
        }
    }
}
