using System;
using System.Diagnostics;
using System.IO;
using System.Runtime;
using System.Text.Json;
using System.Threading;
using Tizen.Applications;
using TizenHueSync.Capture;
using TizenHueSync.Config;
using TizenHueSync.Output;

namespace TizenHueSync
{
    internal sealed class CaptureServiceApp : ServiceApplication
    {
        private readonly object _configLock = new object();
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly TvPowerMonitor _powerMonitor = new TvPowerMonitor();

        private ServiceBootstrapConfig _bootstrap = new ServiceBootstrapConfig();
        private SyncConfig _config = new SyncConfig();
        private string _activeBackendConfigName = "ppi_hw";
        private bool _backendHotSwapRequested;

        private WsConfigClient? _wsClient;
        private HyperHdrFlatBuffersClient? _flatBufClient;
        private Thread? _captureThread;

        private string _lastPowerReported = "on";
        private string _lastActiveBackend = "ppi_hw";
        private double _lastFps;
        private int _lastRc;
        private string? _lastError;

        protected override void OnCreate()
        {
            base.OnCreate();
            _bootstrap = LoadBootstrap();

            _flatBufClient = new HyperHdrFlatBuffersClient(
                _bootstrap.HyperHdrHost,
                _bootstrap.HyperHdrFlatBufPort,
                _bootstrap.HyperHdrOrigin,
                _bootstrap.HyperHdrPriority,
                _bootstrap.FrameWidth,
                _bootstrap.FrameHeight,
                Log);
            _flatBufClient.Start();

            _wsClient = new WsConfigClient(_bootstrap.ControlWsUrl, OnConfigReceived, Log);
            _wsClient.Start();

            _captureThread = new Thread(CaptureLoop) { IsBackground = true, Name = "CaptureOrchestrator" };
            _captureThread.Start();
            Log("[Service] TizenHueSy.CaptureService started.");
        }

        private ServiceBootstrapConfig LoadBootstrap()
        {
            try
            {
                string path = Path.Combine(DirectoryInfo.Resource, "service-bootstrap.json");
                if (File.Exists(path))
                {
                    var loaded = JsonSerializer.Deserialize<ServiceBootstrapConfig>(File.ReadAllText(path));
                    if (loaded != null) return loaded;
                }
            }
            catch (Exception ex)
            {
                Log($"[Bootstrap] Failed to read service-bootstrap.json: {ex.Message}");
            }
            return new ServiceBootstrapConfig();
        }

        private void OnConfigReceived(SyncConfig next)
        {
            lock (_configLock)
            {
                if (!string.Equals(_config.CaptureBackend, next.CaptureBackend, StringComparison.OrdinalIgnoreCase))
                {
                    _backendHotSwapRequested = true;
                }
                _config = next;
            }
            Log($"[Config] Updated: enabled={next.Enabled}, backend={next.CaptureBackend}, mode={next.EdgeMode}");
        }

        private void CaptureLoop()
        {
            ICaptureBackend? backend = null;
            byte[] renderBuffer = new byte[_bootstrap.FrameWidth * _bootstrap.FrameHeight * 3];
            long lastTelemetryMs = 0;

            try
            {
                while (!_cts.IsCancellationRequested)
                {
                    SyncConfig cfg;
                    bool hotSwap;
                    lock (_configLock)
                    {
                        cfg = _config.Clone();
                        hotSwap = _backendHotSwapRequested || backend == null;
                        _backendHotSwapRequested = false;
                        _activeBackendConfigName = cfg.CaptureBackend;
                    }

                    if (hotSwap)
                    {
                        backend?.Dispose();
                        backend = CaptureBackendFactory.Create(_activeBackendConfigName, Log);
                        if (!backend.Initialize(out string? initErr))
                        {
                            _lastRc = -95;
                            _lastError = initErr;
                        }
                    }

                    var power = _powerMonitor.GetPowerState();
                    string powerStr = power == TvPowerState.Standby ? "standby" : "on";
                    if (!string.Equals(powerStr, _lastPowerReported, StringComparison.Ordinal))
                    {
                        _lastPowerReported = powerStr;
                        _ = _wsClient?.SendPowerStateAsync(powerStr);
                    }

                    bool shouldStream = cfg.Enabled && !(cfg.AutoReleaseOnStandby && power == TvPowerState.Standby);
                    _flatBufClient?.SetStreamingEnabled(shouldStream);

                    if (!shouldStream || backend == null)
                    {
                        _lastFps = 0.0;
                        PublishTelemetryIfDue(ref lastTelemetryMs, cfg, powerStr);
                        Thread.Sleep(400);
                        continue;
                    }

                    ISamplingStrategy strategy = SamplingStrategyFactory.Create(cfg);
                    SamplePlan plan = strategy.BuildPlan(cfg);

                    var sw = Stopwatch.StartNew();
                    CaptureBatchResult result = backend.Capture(plan.Points, _cts.Token);
                    sw.Stop();

                    _lastActiveBackend = result.ActiveBackendName;
                    _lastRc = result.ReturnCode;
                    _lastError = result.ErrorMessage;

                    if (result.Success)
                    {
                        EdgeFrame edgeFrame = ColorPipeline.BuildEdgeFrame(
                            plan,
                            result.Samples,
                            cfg.BlackCrushThreshold,
                            cfg.Gamma);

                        EdgeFrameRenderer.Render(edgeFrame, _bootstrap.FrameWidth, _bootstrap.FrameHeight, renderBuffer);
                        byte[] frameCopy = (byte[])renderBuffer.Clone();
                        _flatBufClient?.OfferRgbFrame(frameCopy);

                        double elapsedMs = Math.Max(1.0, sw.Elapsed.TotalMilliseconds);
                        _lastFps = 1000.0 / elapsedMs;
                    }
                    else
                    {
                        _lastFps = 0.0;
                        Thread.Sleep(250);
                    }

                    PublishTelemetryIfDue(ref lastTelemetryMs, cfg, powerStr);
                    if (backend.RecommendedCycleDelayMs > 0)
                    {
                        Thread.Sleep(backend.RecommendedCycleDelayMs);
                    }
                }
            }
            finally
            {
                backend?.Dispose();
            }
        }

        private void PublishTelemetryIfDue(ref long lastTelemetryMs, SyncConfig cfg, string powerStr)
        {
            long now = Environment.TickCount64;
            if ((now - lastTelemetryMs) < 1000) return;
            lastTelemetryMs = now;

            _ = _wsClient?.SendTelemetryAsync(new TelemetrySnapshot
            {
                TvModel = _bootstrap.TvModel,
                TvPowerState = powerStr,
                ActiveCaptureBackend = _lastActiveBackend,
                ActualFps = _lastFps,
                TotalSamplePoints = cfg.CustomPoints?.Count ?? cfg.EdgeDistribution.TotalPoints,
                LastRc = _lastRc,
                LastError = _lastError,
                HyperHdrFlatBufConnected = _flatBufClient?.IsConnected ?? false
            });
        }

        protected override void OnAppControlReceived(AppControlReceivedEventArgs e)
        {
            base.OnAppControlReceived(e);
            string command = "start";
            try
            {
                if (e.ReceivedAppControl.ExtraData.TryGet("command", out string c))
                {
                    command = c;
                }
            }
            catch { }

            if (string.Equals(command, "stop", StringComparison.OrdinalIgnoreCase))
            {
                Log("[AppControl] Received stop command.");
                Exit();
                return;
            }

            Log($"[AppControl] Received '{command}' wake-up; refreshing control & HyperHDR connections.");
            _wsClient?.ReconnectNow();
            _flatBufClient?.ReconnectNow();
        }

        protected override void OnTerminate()
        {
            _cts.Cancel();
            _captureThread?.Join(2000);
            _wsClient?.Dispose();
            _flatBufClient?.Dispose();
            _cts.Dispose();
            base.OnTerminate();
        }

        private static void Log(string msg) => Console.WriteLine($"{DateTime.UtcNow:O} {msg}");

        private static void Main(string[] args)
        {
            // Tizen dotnet-launcher ignores runtimeconfig.json; force Batch GC programmatically.
            GCSettings.LatencyMode = GCLatencyMode.Batch;
            new CaptureServiceApp().Run(args);
        }
    }
}
