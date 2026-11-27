using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace TizenHueSync.Config
{
    public sealed class ServiceBootstrapConfig
    {
        [JsonPropertyName("tv_model")]
        public string TvModel { get; set; } = "Samsung 65QN90B";

        [JsonPropertyName("control_ws_url")]
        public string ControlWsUrl { get; set; } = "ws://192.0.2.10:8765/ws/tv";

        [JsonPropertyName("hyperhdr_host")]
        public string HyperHdrHost { get; set; } = "192.0.2.10";

        [JsonPropertyName("hyperhdr_flatbuf_port")]
        public int HyperHdrFlatBufPort { get; set; } = 19400;

        [JsonPropertyName("hyperhdr_priority")]
        public int HyperHdrPriority { get; set; } = 150;

        [JsonPropertyName("hyperhdr_origin")]
        public string HyperHdrOrigin { get; set; } = "TizenHueSync Samsung 65QN90B";

        [JsonPropertyName("frame_width")]
        public int FrameWidth { get; set; } = 64;

        [JsonPropertyName("frame_height")]
        public int FrameHeight { get; set; } = 36;
    }

    public sealed class EdgeDistributionConfig
    {
        [JsonPropertyName("left")]
        public int Left { get; set; } = 3;

        [JsonPropertyName("top")]
        public int Top { get; set; } = 0;

        [JsonPropertyName("right")]
        public int Right { get; set; } = 3;

        [JsonPropertyName("bottom")]
        public int Bottom { get; set; } = 0;

        public int TotalPoints => Math.Max(0, Left) + Math.Max(0, Top) + Math.Max(0, Right) + Math.Max(0, Bottom);
    }

    public sealed class EdgeInsetConfig
    {
        [JsonPropertyName("horizontal")]
        public int Horizontal { get; set; } = 6;

        [JsonPropertyName("vertical")]
        public int Vertical { get; set; } = 8;
    }

    public sealed class CustomPointConfig
    {
        [JsonPropertyName("x")]
        public double X { get; set; }

        [JsonPropertyName("y")]
        public double Y { get; set; }

        [JsonPropertyName("weight")]
        public double Weight { get; set; } = 1.0;
    }

    /// <summary>
    /// Runtime configuration contract mirrored from contracts/config-schema.json.
    /// </summary>
    public sealed class SyncConfig
    {
        [JsonPropertyName("enabled")]
        public bool Enabled { get; set; } = true;

        [JsonPropertyName("capture_backend")]
        public string CaptureBackend { get; set; } = "ppi_hw";

        [JsonPropertyName("edge_mode")]
        public string EdgeMode { get; set; } = "vertical_bars";

        [JsonPropertyName("edge_distribution")]
        public EdgeDistributionConfig EdgeDistribution { get; set; } = new EdgeDistributionConfig();

        [JsonPropertyName("edge_inset_percent")]
        public EdgeInsetConfig EdgeInsetPercent { get; set; } = new EdgeInsetConfig();

        [JsonPropertyName("custom_points")]
        public List<CustomPointConfig>? CustomPoints { get; set; }

        [JsonPropertyName("brightness")]
        public int Brightness { get; set; } = 85;

        [JsonPropertyName("gamma")]
        public double Gamma { get; set; } = 1.6;

        [JsonPropertyName("black_crush_threshold")]
        public int BlackCrushThreshold { get; set; } = 18;

        [JsonPropertyName("smoothing_ms")]
        public int SmoothingMs { get; set; } = 160;

        [JsonPropertyName("auto_release_on_standby")]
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
                    Left = EdgeDistribution?.Left ?? 3,
                    Top = EdgeDistribution?.Top ?? 0,
                    Right = EdgeDistribution?.Right ?? 3,
                    Bottom = EdgeDistribution?.Bottom ?? 0
                },
                EdgeInsetPercent = new EdgeInsetConfig
                {
                    Horizontal = EdgeInsetPercent?.Horizontal ?? 6,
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
