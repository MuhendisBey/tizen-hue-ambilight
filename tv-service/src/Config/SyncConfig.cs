using System;
using System.Collections.Generic;

namespace TizenHueSync.Config
{
    public sealed class TelemetrySnapshot
    {
        public string TvModel { get; set; } = "Samsung 65QN90B";
        public string TvPowerState { get; set; } = "on";
        public string ActiveCaptureBackend { get; set; } = "ppi_hw";
        public double ActualFps { get; set; }
        public int TotalSamplePoints { get; set; }
        public int LastRc { get; set; }
        public string? LastError { get; set; }
        public bool HyperHdrFlatBufConnected { get; set; }
    }

    public sealed class ServiceBootstrapConfig
    {
        public string TvModel { get; set; } = "Samsung 65QN90B";
        public string ControlWsUrl { get; set; } = "ws://192.0.2.10:8765/ws/tv";
        public string HyperHdrHost { get; set; } = "192.0.2.10";
        public int HyperHdrFlatBufPort { get; set; } = 19400;
        public int HyperHdrPriority { get; set; } = 150;
        public string HyperHdrOrigin { get; set; } = "TizenHueSync Samsung 65QN90B";
        public int FrameWidth { get; set; } = 64;
        public int FrameHeight { get; set; } = 36;
    }

    public sealed class EdgeDistributionConfig
    {
        public int Left { get; set; } = 4;
        public int Top { get; set; } = 0;
        public int Right { get; set; } = 4;
        public int Bottom { get; set; } = 0;

        public int TotalPoints => Math.Max(0, Left) + Math.Max(0, Top) + Math.Max(0, Right) + Math.Max(0, Bottom);
    }

    public sealed class EdgeInsetConfig
    {
        public int Horizontal { get; set; } = 10;
        public int Vertical { get; set; } = 8;
    }

    public sealed class CustomPointConfig
    {
        public double X { get; set; }
        public double Y { get; set; }
        public double Weight { get; set; } = 1.0;
    }

    /// <summary>
    /// Runtime configuration contract mirrored from contracts/config-schema.json.
    /// </summary>
    public sealed class SyncConfig
    {
        public bool Enabled { get; set; } = true;
        public string CaptureBackend { get; set; } = "ppi_hw";
        public string EdgeMode { get; set; } = "vertical_bars";
        public EdgeDistributionConfig EdgeDistribution { get; set; } = new EdgeDistributionConfig();
        public EdgeInsetConfig EdgeInsetPercent { get; set; } = new EdgeInsetConfig();
        public List<CustomPointConfig>? CustomPoints { get; set; }
        public int Brightness { get; set; } = 85;
        public double Gamma { get; set; } = 1.45;
        public int BlackCrushThreshold { get; set; } = 12;
        public int SmoothingMs { get; set; } = 260;
        public bool AutoReleaseOnStandby { get; set; } = true;

        public SyncConfig Clone()
        {
            List<CustomPointConfig>? customCopy = null;
            if (CustomPoints != null)
            {
                customCopy = new List<CustomPointConfig>(CustomPoints.Count);
                foreach (var p in CustomPoints)
                {
                    customCopy.Add(new CustomPointConfig { X = p.X, Y = p.Y, Weight = p.Weight });
                }
            }
            return new SyncConfig
            {
                Enabled = Enabled,
                CaptureBackend = CaptureBackend,
                EdgeMode = EdgeMode,
                EdgeDistribution = new EdgeDistributionConfig
                {
                    Left = EdgeDistribution?.Left ?? 4,
                    Top = EdgeDistribution?.Top ?? 0,
                    Right = EdgeDistribution?.Right ?? 4,
                    Bottom = EdgeDistribution?.Bottom ?? 0
                },
                EdgeInsetPercent = new EdgeInsetConfig
                {
                    Horizontal = EdgeInsetPercent?.Horizontal ?? 10,
                    Vertical = EdgeInsetPercent?.Vertical ?? 8
                },
                CustomPoints = customCopy,
                Brightness = Brightness,
                Gamma = Gamma,
                BlackCrushThreshold = BlackCrushThreshold,
                SmoothingMs = SmoothingMs,
                AutoReleaseOnStandby = AutoReleaseOnStandby
            };
        }
    }
}
