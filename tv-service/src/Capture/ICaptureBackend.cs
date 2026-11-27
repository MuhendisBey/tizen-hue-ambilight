using System;
using System.Collections.Generic;
using System.Threading;

namespace TizenHueSync.Capture
{
    public enum ScreenEdge
    {
        Left,
        Top,
        Right,
        Bottom,
        Custom
    }

    public readonly struct NormalizedSamplePoint
    {
        public readonly ScreenEdge Edge;
        public readonly int EdgeIndex;
        public readonly double X;
        public readonly double Y;
        public readonly double Weight;

        public NormalizedSamplePoint(ScreenEdge edge, int edgeIndex, double x, double y, double weight = 1.0)
        {
            Edge = edge;
            EdgeIndex = edgeIndex;
            X = x;
            Y = y;
            Weight = weight;
        }
    }

    /// <summary>
    /// Raw 10-bit (0..1023) RGB sample returned by an ICaptureBackend.
    /// </summary>
    public readonly struct Rgb10Sample
    {
        public readonly int R;
        public readonly int G;
        public readonly int B;

        public Rgb10Sample(int r, int g, int b)
        {
            R = r;
            G = g;
            B = b;
        }
    }

    public sealed class CaptureBatchResult
    {
        public bool Success { get; set; }
        /// <summary>0 = ok, -1 = transient not ready, -4 = DRM copy protection, -95 = unsupported.</summary>
        public int ReturnCode { get; set; }
        public string ActiveBackendName { get; set; } = string.Empty;
        public string? ErrorMessage { get; set; }
        public Rgb10Sample[] Samples { get; set; } = Array.Empty<Rgb10Sample>();
        public int CaptureCycleMs { get; set; }
    }

    /// <summary>
    /// Strategy interface decoupling physical TV capture mechanisms from sampling/color/output pipelines.
    /// </summary>
    public interface ICaptureBackend : IDisposable
    {
        string Name { get; }
        string ActiveBackendName { get; }
        int RecommendedCycleDelayMs { get; }
        bool Initialize(out string? error);
        CaptureBatchResult Capture(IReadOnlyList<NormalizedSamplePoint> points, CancellationToken token);
    }
}
