using System;
using TizenHueSync.Capture;

namespace TizenHueSync.Output
{
    /// <summary>
    /// Renders an EdgeFrame into a 64x36 RGB24 image for HyperHDR FlatBuffers streaming.
    /// - Edges with 0 samples remain strictly pure black (0, 0, 0) (zero bleed).
    /// - Corners where two active edges meet apply smooth bilinear corner blending.
    /// </summary>
    public static class EdgeFrameRenderer
    {
        public const int DefaultWidth = 64;
        public const int DefaultHeight = 36;

        public static byte[] Render(EdgeFrame frame, int width = DefaultWidth, int height = DefaultHeight)
        {
            var img = new byte[width * height * 3];
            Render(frame, width, height, img);
            return img;
        }

        public static void Render(EdgeFrame frame, int width, int height, byte[] dst)
        {
            if (width < 8 || height < 8) throw new ArgumentOutOfRangeException(nameof(width));
            if (dst == null || dst.Length != width * height * 3)
            {
                throw new ArgumentException("Destination buffer must be width*height*3 bytes.", nameof(dst));
            }

            bool hasTop = frame.Top.Length > 0;
            bool hasRight = frame.Right.Length > 0;
            bool hasBottom = frame.Bottom.Length > 0;
            bool hasLeft = frame.Left.Length > 0;

            for (int y = 0; y < height; y++)
            {
                double ny = (y + 0.5) / height;
                double dTop = y + 0.5;
                double dBottom = height - y - 0.5;

                for (int x = 0; x < width; x++)
                {
                    double nx = (x + 0.5) / width;
                    double dLeft = x + 0.5;
                    double dRight = width - x - 0.5;

                    double minDist = Math.Min(Math.Min(dTop, dBottom), Math.Min(dLeft, dRight));
                    Rgb8 color;

                    if (minDist == dTop)
                    {
                        color = hasTop ? SampleEdge(frame.Top, (double)x / (width - 1)) : new Rgb8(0, 0, 0);
                        color = BlendCornerIfActive(color, hasTop, dTop, hasLeft, dLeft, frame.Left, 1.0 - ny, hasRight, dRight, frame.Right, ny);
                    }
                    else if (minDist == dBottom)
                    {
                        color = hasBottom ? SampleEdge(frame.Bottom, (double)(width - 1 - x) / (width - 1)) : new Rgb8(0, 0, 0);
                        color = BlendCornerIfActive(color, hasBottom, dBottom, hasLeft, dLeft, frame.Left, 1.0 - ny, hasRight, dRight, frame.Right, ny);
                    }
                    else if (minDist == dRight)
                    {
                        color = hasRight ? SampleEdge(frame.Right, (double)y / (height - 1)) : new Rgb8(0, 0, 0);
                        color = BlendCornerIfActive(color, hasRight, dRight, hasTop, dTop, frame.Top, nx, hasBottom, dBottom, frame.Bottom, 1.0 - nx);
                    }
                    else
                    {
                        color = hasLeft ? SampleEdge(frame.Left, (double)(height - 1 - y) / (height - 1)) : new Rgb8(0, 0, 0);
                        color = BlendCornerIfActive(color, hasLeft, dLeft, hasTop, dTop, frame.Top, nx, hasBottom, dBottom, frame.Bottom, 1.0 - nx);
                    }

                    int offset = (y * width + x) * 3;
                    dst[offset] = color.R;
                    dst[offset + 1] = color.G;
                    dst[offset + 2] = color.B;
                }
            }
        }

        private static Rgb8 BlendCornerIfActive(
            Rgb8 primaryColor,
            bool primaryActive,
            double primaryDist,
            bool adjAActive,
            double adjADist,
            Rgb8[] adjASamples,
            double adjAS,
            bool adjBActive,
            double adjBDist,
            Rgb8[] adjBSamples,
            double adjBS)
        {
            // Never bleed an active adjacent edge onto an unconfigured (0-point) edge.
            if (!primaryActive) return primaryColor;

            bool useA = adjAActive && (!adjBActive || adjADist <= adjBDist);
            bool useB = adjBActive && !useA;
            if (!useA && !useB) return primaryColor;

            double adjDist = useA ? adjADist : adjBDist;
            double ratio = primaryDist / (primaryDist + adjDist);
            // Smooth corner blending inside the 45-degree diagonal zone (ratio near 0.5)
            double blend = Math.Clamp((ratio - 0.25) / 0.5, 0.0, 0.5);
            if (blend <= 0.0) return primaryColor;

            Rgb8 adjColor = useA ? SampleEdge(adjASamples, adjAS) : SampleEdge(adjBSamples, adjBS);
            return Lerp(primaryColor, adjColor, blend);
        }

        private static Rgb8 SampleEdge(Rgb8[] samples, double s)
        {
            if (samples.Length == 0) return new Rgb8(0, 0, 0);
            if (samples.Length == 1) return samples[0];

            double clampedS = Math.Clamp(s, 0.0, 1.0);
            double t = clampedS * (samples.Length - 1);
            int lo = Math.Min((int)t, samples.Length - 1);
            int hi = Math.Min(lo + 1, samples.Length - 1);
            double frac = t - lo;
            return Lerp(samples[lo], samples[hi], frac);
        }

        private static Rgb8 Lerp(Rgb8 a, Rgb8 b, double t)
        {
            byte r = (byte)Math.Clamp((int)Math.Round(a.R + (b.R - a.R) * t), 0, 255);
            byte g = (byte)Math.Clamp((int)Math.Round(a.G + (b.G - a.G) * t), 0, 255);
            byte bl = (byte)Math.Clamp((int)Math.Round(a.B + (b.B - a.B) * t), 0, 255);
            return new Rgb8(r, g, bl);
        }
    }
}
