using System;
using System.Collections.Generic;
using System.Threading;
using TizenHueSync.Capture;
using TizenHueSync.Config;
using TizenHueSync.Output;
using Xunit;

namespace TizenHueSync.Tests
{
    internal sealed class StubBackend : ICaptureBackend
    {
        private readonly Func<CaptureBatchResult> _onCapture;
        private readonly bool _initOk;

        public StubBackend(string name, bool initOk, Func<CaptureBatchResult> onCapture)
        {
            Name = name;
            _initOk = initOk;
            _onCapture = onCapture;
        }

        public string Name { get; }
        public string ActiveBackendName => Name;
        public int RecommendedCycleDelayMs => 0;

        public bool Initialize(out string? error)
        {
            error = _initOk ? null : "stub init failed";
            return _initOk;
        }

        public CaptureBatchResult Capture(IReadOnlyList<NormalizedSamplePoint> points, CancellationToken token) => _onCapture();
        public void Dispose() { }
    }

    public class TizenHueSyncTests
    {
        [Fact]
        public void ColorPipeline_CrushesDarkNoiseToPureZero()
        {
            // Threshold 18 (8-bit) = 72 in 10-bit
            var darkNoise = new Rgb10Sample(60, 70, 50);
            var crushed = ColorPipeline.Process10BitSample(darkNoise, blackCrush8Bit: 18, gamma: 1.6);
            Assert.Equal(0, crushed.R);
            Assert.Equal(0, crushed.G);
            Assert.Equal(0, crushed.B);

            var brightRed = new Rgb10Sample(1023, 0, 0);
            var outColor = ColorPipeline.Process10BitSample(brightRed, blackCrush8Bit: 18, gamma: 1.6);
            Assert.Equal(255, outColor.R);
            Assert.Equal(0, outColor.G);
            Assert.Equal(0, outColor.B);
        }

        [Fact]
        public void ChromaWeightedSolver_PrefersVividAccentOverPaleGrey()
        {
            var pale = new Rgb8(200, 200, 200);   // chroma = 0
            var vivid = new Rgb8(255, 20, 20);    // chroma = 235
            var collapsed = ColorPipeline.CollapseChromaWeighted(new[] { pale, pale, vivid });
            Assert.True(collapsed.R > 240);
            Assert.True(collapsed.G < 40);
            Assert.True(collapsed.B < 40);
        }

        [Fact]
        public void ChromaWeightedSolver_CapsSinglePointFlashAgainstDarkBackground()
        {
            var dark = new Rgb8(0, 0, 0);
            var warmHand = new Rgb8(200, 135, 95);
            // 1 bright point among 4 points -> spatialMeanPeak = 50 -> targetPeak <= 57.5
            var collapsed = ColorPipeline.CollapseChromaWeighted(new[] { dark, dark, dark, warmHand });
            Assert.True(collapsed.R <= 60, $"Expected R <= 60 to avoid flash, got {collapsed.R}");
            Assert.True(collapsed.R > collapsed.G && collapsed.G > collapsed.B);
        }

        [Fact]
        public void ColorPipeline_GammaAboveOneRollsOffShadowsSmoothly()
        {
            // Half-scale 10-bit input (512) with gamma > 1.0 should compress rather than lift above linear 128
            var mid = new Rgb10Sample(512, 512, 512);
            var outColor = ColorPipeline.Process10BitSample(mid, blackCrush8Bit: 12, gamma: 1.45);
            Assert.InRange(outColor.R, 70, 120);
        }

        [Fact]
        public void EdgeTemporalFilter_DampensSingleFrameHandFlashAndConvergesOnSustainedScene()
        {
            var filter = new EdgeTemporalFilter();
            var baseline = new EdgeFrame
            {
                Left = new[] { new Rgb8(10, 10, 20) },
                Right = new[] { new Rgb8(10, 10, 20) }
            };
            var spike = new EdgeFrame
            {
                Left = new[] { new Rgb8(220, 140, 90) },
                Right = new[] { new Rgb8(10, 10, 20) }
            };

            filter.Apply(baseline, dtMs: 80, smoothingMs: 260);
            var afterOneFrame = filter.Apply(spike, dtMs: 80, smoothingMs: 260);
            Assert.True(afterOneFrame.Left[0].R < 100, $"Expected damped initial rise, got R={afterOneFrame.Left[0].R}");

            EdgeFrame sustained = afterOneFrame;
            for (int i = 0; i < 20; i++)
            {
                sustained = filter.Apply(spike, dtMs: 80, smoothingMs: 260);
            }
            Assert.True(sustained.Left[0].R > 205, $"Expected convergence on sustained scene, got R={sustained.Left[0].R}");
        }

        [Fact]
        public void SamplingStrategies_SupportAsymmetricAndCustomModes()
        {
            var cfg = new SyncConfig
            {
                EdgeMode = "three_sided_gradient",
                EdgeDistribution = new EdgeDistributionConfig { Left = 2, Top = 6, Right = 2, Bottom = 4 }
            };
            var plan = SamplingStrategyFactory.Create(cfg).BuildPlan(cfg);
            // 3-sided skips bottom edge even if bottom > 0 in distribution
            Assert.Equal(10, plan.Points.Count);
            Assert.False(plan.CollapseVerticalBars);

            cfg.CustomPoints = new List<CustomPointConfig>
            {
                new CustomPointConfig { X = 0.05, Y = 0.5, Weight = 1.5 },
                new CustomPointConfig { X = 0.95, Y = 0.5, Weight = 1.5 }
            };
            var customPlan = SamplingStrategyFactory.Create(cfg).BuildPlan(cfg);
            Assert.Equal("custom_points", customPlan.Mode);
            Assert.Equal(2, customPlan.Points.Count);
        }

        [Fact]
        public void EdgeFrameRenderer_KeepsZeroCountEdgesPureBlackWithZeroBleed()
        {
            var frame = new EdgeFrame
            {
                Left = new[] { new Rgb8(255, 0, 0) },
                Right = new[] { new Rgb8(0, 0, 255) },
                Top = Array.Empty<Rgb8>(),
                Bottom = Array.Empty<Rgb8>()
            };

            byte[] img = EdgeFrameRenderer.Render(frame, 64, 36);
            // Center of top edge (x=32, y=0) MUST be pure black (0,0,0)
            int topCenter = (0 * 64 + 32) * 3;
            Assert.Equal(0, img[topCenter]);
            Assert.Equal(0, img[topCenter + 1]);
            Assert.Equal(0, img[topCenter + 2]);

            // Center of left edge (x=0, y=18) MUST be pure red (255,0,0)
            int leftCenter = (18 * 64 + 0) * 3;
            Assert.Equal(255, img[leftCenter]);
            Assert.Equal(0, img[leftCenter + 1]);
            Assert.Equal(0, img[leftCenter + 2]);
        }

        [Fact]
        public void FallbackBackend_SwitchesToPpiAfterThreeDrmBlocksAndRecovers()
        {
            long clock = 0;
            int primaryRc = -4;
            var primary = new StubBackend("video_plane", true, () => new CaptureBatchResult
            {
                Success = primaryRc == 0,
                ReturnCode = primaryRc,
                ActiveBackendName = "video_plane"
            });
            var fallback = new StubBackend("ppi_hw", true, () => new CaptureBatchResult
            {
                Success = true,
                ReturnCode = 0,
                ActiveBackendName = "ppi_hw"
            });

            using var hybrid = new FallbackCaptureBackend(primary, fallback, _ => { }, () => clock);
            Assert.True(hybrid.Initialize(out _));

            var pts = new[] { new NormalizedSamplePoint(ScreenEdge.Left, 0, 0.06, 0.5) };
            // rc=-4 #1 & #2 stay on primary
            Assert.Equal(-4, hybrid.Capture(pts, CancellationToken.None).ReturnCode);
            Assert.Equal(-4, hybrid.Capture(pts, CancellationToken.None).ReturnCode);
            // rc=-4 #3 degrades immediately to ppi_hw
            var r3 = hybrid.Capture(pts, CancellationToken.None);
            Assert.True(r3.Success);
            Assert.Equal("ppi_hw", hybrid.ActiveBackendName);

            // Recovery probe after 2s hands back to video_plane when rc==0
            primaryRc = 0;
            clock = 2500;
            var r4 = hybrid.Capture(pts, CancellationToken.None);
            Assert.True(r4.Success);
            Assert.Equal("video_plane", hybrid.ActiveBackendName);
        }

        [Fact]
        public void PowerMonitor_ExtractsStandbyAndOnStatesSafely()
        {
            Assert.Equal(TvPowerState.Standby, TvPowerMonitor.ParsePowerState("{\"device\":{\"PowerState\":\"standby\"}}"));
            Assert.Equal(TvPowerState.On, TvPowerMonitor.ParsePowerState("{\"device\":{\"PowerState\":\"on\"}}"));
            Assert.Equal(TvPowerState.On, TvPowerMonitor.ParsePowerState("{}"));
        }

        [Fact]
        public void MiniJson_ParsesBootstrapAndSyncConfigAccurately()
        {
            string bootJson = "{\"tv_model\":\"Samsung 65QN90B\",\"control_ws_url\":\"ws://192.0.2.10:8765/ws/tv\",\"hyperhdr_host\":\"192.0.2.10\",\"hyperhdr_flatbuf_port\":19400,\"hyperhdr_priority\":150,\"hyperhdr_origin\":\"TizenAmbiS\",\"frame_width\":64,\"frame_height\":36}";
            var boot = MiniJson.ParseBootstrap(bootJson);
            Assert.Equal("Samsung 65QN90B", boot.TvModel);
            Assert.Equal("ws://192.0.2.10:8765/ws/tv", boot.ControlWsUrl);
            Assert.Equal("192.0.2.10", boot.HyperHdrHost);
            Assert.Equal(19400, boot.HyperHdrFlatBufPort);
            Assert.Equal(150, boot.HyperHdrPriority);
            Assert.Equal("TizenAmbiS", boot.HyperHdrOrigin);

            string cfgJson = "{\"type\":\"config\",\"config\":{\"enabled\":true,\"capture_backend\":\"ppi_hw\",\"edge_mode\":\"vertical_bars\",\"edge_distribution\":{\"left\":3,\"top\":0,\"right\":3,\"bottom\":0},\"brightness\":90,\"gamma\":1.8,\"smoothing_ms\":180}}";
            var cfg = MiniJson.ParseSyncConfig(cfgJson);
            Assert.True(cfg.Enabled);
            Assert.Equal("ppi_hw", cfg.CaptureBackend);
            Assert.Equal("vertical_bars", cfg.EdgeMode);
            Assert.Equal(3, cfg.EdgeDistribution.Left);
            Assert.Equal(3, cfg.EdgeDistribution.Right);
            Assert.Equal(90, cfg.Brightness);
            Assert.Equal(1.8, cfg.Gamma);
            Assert.Equal(180, cfg.SmoothingMs);

            var snap = new TelemetrySnapshot
            {
                TvModel = "Samsung 65QN90B",
                TvPowerState = "on",
                ActiveCaptureBackend = "ppi_hw",
                ActualFps = 16.7,
                TotalSamplePoints = 6,
                LastRc = 0,
                HyperHdrFlatBufConnected = true
            };
            string teleJson = MiniJson.SerializeTelemetry(snap);
            Assert.Contains("\"actual_fps\":16.7", teleJson);
            Assert.Contains("\"active_capture_backend\":\"ppi_hw\"", teleJson);
            Assert.Contains("\"hyperhdr_flatbuf_connected\":true", teleJson);
        }

        [Fact]
        public void FlatBuffersProtocol_FramesBigEndianHeaderAndRoundTrips()
        {
            byte[] reg = HyperHdrFlatBuffersProtocol.EncodeRegister("TizenHueSync", 150);
            byte[] framed = HyperHdrFlatBuffersProtocol.Frame(reg);
            int len = HyperHdrFlatBuffersProtocol.ReadBigEndianLength(framed);
            Assert.Equal(reg.Length, len);

            byte[] rgb = new byte[64 * 36 * 3];
            byte[] img = HyperHdrFlatBuffersProtocol.EncodeRawImage(rgb, 64, 36);
            Assert.True(img.Length > rgb.Length);
        }
    }
}
