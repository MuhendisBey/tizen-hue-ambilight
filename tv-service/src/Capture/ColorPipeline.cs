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
    /// 10-bit black-level crush, non-linear gamma curve, and chroma-weighted vertical bar solver.
    /// </summary>
    public static class ColorPipeline
    {
        private const double Epsilon = 1.0;

        public static Rgb8 Process10BitSample(Rgb10Sample raw, int blackCrush8Bit, double gamma)
        {
            double threshold10 = Math.Clamp(blackCrush8Bit, 0, 80) * 4.0; // 8-bit floor -> 10-bit (0..1023)
            int maxChannel = Math.Max(raw.R, Math.Max(raw.G, raw.B));
            if (maxChannel <= threshold10)
            {
                return new Rgb8(0, 0, 0);
            }

            double safeGamma = Math.Clamp(gamma, 1.0, 2.8);
            double invGamma = 1.0 / safeGamma;

            byte r = ToneCurveChannel(raw.R, threshold10, invGamma);
            byte g = ToneCurveChannel(raw.G, threshold10, invGamma);
            byte b = ToneCurveChannel(raw.B, threshold10, invGamma);
            return new Rgb8(r, g, b);
        }

        private static byte ToneCurveChannel(int val10, double threshold10, double invGamma)
        {
            double clamped = Math.Clamp(val10, 0, 1023);
            if (clamped <= threshold10) return 0;

            double denom = 1023.0 - threshold10;
            double normalized = denom > 1.0 ? (clamped - threshold10) / denom : 0.0;
            double curved = Math.Pow(Math.Clamp(normalized, 0.0, 1.0), invGamma);
            return (byte)Math.Clamp((int)Math.Round(curved * 255.0), 0, 255);
        }

        /// <summary>
        /// Collapses multiple samples along an edge using chroma-squared weighting: w_i = C_i^2 + epsilon.
        /// Prevents pale/grey UI regions from diluting vivid scene accents on single-zone Play Bars.
        /// </summary>
        public static Rgb8 CollapseChromaWeighted(IReadOnlyList<Rgb8> samples, IReadOnlyList<double>? pointWeights = null)
        {
            if (samples.Count == 0) return new Rgb8(0, 0, 0);
            if (samples.Count == 1) return samples[0];

            double sumW = 0.0, sumR = 0.0, sumG = 0.0, sumB = 0.0;
            for (int i = 0; i < samples.Count; i++)
            {
                Rgb8 c = samples[i];
                int max = Math.Max(c.R, Math.Max(c.G, c.B));
                int min = Math.Min(c.R, Math.Min(c.G, c.B));
                double chroma = max - min;
                double pw = (pointWeights != null && i < pointWeights.Count) ? pointWeights[i] : 1.0;
                double w = ((chroma * chroma) + Epsilon) * pw;

                sumW += w;
                sumR += c.R * w;
                sumG += c.G * w;
                sumB += c.B * w;
            }

            if (sumW <= 0.0) return new Rgb8(0, 0, 0);
            return new Rgb8(
                (byte)Math.Clamp((int)Math.Round(sumR / sumW), 0, 255),
                (byte)Math.Clamp((int)Math.Round(sumG / sumW), 0, 255),
                (byte)Math.Clamp((int)Math.Round(sumB / sumW), 0, 255)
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
}
