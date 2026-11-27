using System;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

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

    /// <summary>
    /// Persistent WebSocket client talking to control-service (/ws/tv) for live config push and telemetry.
    /// </summary>
    public sealed class WsConfigClient : IDisposable
    {
        private readonly Uri _endpoint;
        private readonly Action<SyncConfig> _onConfigUpdated;
        private readonly Action<string> _log;
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly SemaphoreSlim _sendLock = new SemaphoreSlim(1, 1);
        private ClientWebSocket? _ws;
        private Task? _loopTask;
        private int _reconnectRequested;

        public WsConfigClient(string wsUrl, Action<SyncConfig> onConfigUpdated, Action<string> log)
        {
            _endpoint = new Uri(wsUrl);
            _onConfigUpdated = onConfigUpdated;
            _log = log;
        }

        public bool IsConnected => _ws != null && _ws.State == WebSocketState.Open;

        public void Start()
        {
            _loopTask = Task.Run(() => RunLoopAsync(_cts.Token));
        }

        public void ReconnectNow()
        {
            Interlocked.Exchange(ref _reconnectRequested, 1);
        }

        public async Task SendPowerStateAsync(string powerState)
        {
            var json = JsonSerializer.Serialize(new { type = "power_state", state = powerState });
            await SendTextAsync(json);
        }

        public async Task SendTelemetryAsync(TelemetrySnapshot t)
        {
            var payload = new
            {
                type = "telemetry",
                tv_model = t.TvModel,
                tv_power_state = t.TvPowerState,
                active_capture_backend = t.ActiveCaptureBackend,
                actual_fps = Math.Round(t.ActualFps, 1),
                total_sample_points = t.TotalSamplePoints,
                last_rc = t.LastRc,
                last_error = t.LastError,
                hyperhdr_flatbuf_connected = t.HyperHdrFlatBufConnected
            };
            await SendTextAsync(JsonSerializer.Serialize(payload));
        }

        private async Task SendTextAsync(string json)
        {
            var ws = _ws;
            if (ws == null || ws.State != WebSocketState.Open) return;
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            await _sendLock.WaitAsync(_cts.Token).ConfigureAwait(false);
            try
            {
                if (ws.State == WebSocketState.Open)
                {
                    await ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, _cts.Token)
                        .ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                _log($"[WsConfigClient] send failed: {ex.Message}");
            }
            finally
            {
                _sendLock.Release();
            }
        }

        private async Task RunLoopAsync(CancellationToken token)
        {
            int backoffMs = 1000;
            while (!token.IsCancellationRequested)
            {
                using var ws = new ClientWebSocket();
                try
                {
                    using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                    connectCts.CancelAfter(TimeSpan.FromSeconds(5));
                    await ws.ConnectAsync(_endpoint, connectCts.Token).ConfigureAwait(false);
                    _ws = ws;
                    backoffMs = 1000;
                    _log($"[WsConfigClient] connected to {_endpoint}");

                    await ReceiveLoopAsync(ws, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _log($"[WsConfigClient] disconnected: {ex.Message}");
                }
                finally
                {
                    _ws = null;
                }

                if (token.IsCancellationRequested) break;
                int waited = 0;
                while (waited < backoffMs && !token.IsCancellationRequested)
                {
                    if (Interlocked.Exchange(ref _reconnectRequested, 0) == 1) break;
                    await Task.Delay(250, token).ConfigureAwait(false);
                    waited += 250;
                }
                backoffMs = Math.Min(backoffMs * 2, 10000);
            }
        }

        private async Task ReceiveLoopAsync(ClientWebSocket ws, CancellationToken token)
        {
            var buffer = new byte[8192];
            using var ms = new MemoryStream();
            while (!token.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                ms.SetLength(0);
                WebSocketReceiveResult result;
                do
                {
                    result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), token).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close) return;
                    ms.Write(buffer, 0, result.Count);
                } while (!result.EndOfMessage);

                if (result.MessageType != WebSocketMessageType.Text) continue;
                HandleInboundMessage(Encoding.UTF8.GetString(ms.ToArray()));
            }
        }

        private void HandleInboundMessage(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (!root.TryGetProperty("type", out var typeProp)) return;
                if (typeProp.GetString() != "config") return;
                if (!root.TryGetProperty("config", out var cfgProp)) return;

                var next = JsonSerializer.Deserialize<SyncConfig>(cfgProp.GetRawText());
                if (next != null) _onConfigUpdated(next);
            }
            catch (Exception ex)
            {
                _log($"[WsConfigClient] invalid config message: {ex.Message}");
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { _loopTask?.Wait(1500); } catch { }
            _cts.Dispose();
            _sendLock.Dispose();
        }
    }
}
