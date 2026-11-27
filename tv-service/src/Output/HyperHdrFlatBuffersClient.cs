using System;
using System.Net.Sockets;
using System.Threading;
using Google.FlatBuffers;

namespace TizenHueSync.Output
{
    /// <summary>
    /// Wire-compatible Google.FlatBuffers encoder/decoder for HyperHDR TCP 19400
    /// (hyperhdr_request.fbs / hyperhdr_reply.fbs) with 4-byte big-endian framing.
    /// </summary>
    public static class HyperHdrFlatBuffersProtocol
    {
        private const byte CommandImage = 2;
        private const byte CommandClear = 3;
        private const byte CommandRegister = 4;
        private const byte ImageTypeRawImage = 1;

        public const int MinPriority = 50;
        public const int MaxPriority = 250;

        public readonly struct Reply
        {
            public readonly string? Error;
            public readonly int Video;
            public readonly int Registered;

            public Reply(string? error, int video, int registered)
            {
                Error = error;
                Video = video;
                Registered = registered;
            }
        }

        public static byte[] EncodeRegister(string origin, int priority)
        {
            int clampedPriority = Math.Clamp(priority, MinPriority, MaxPriority);
            var b = new FlatBufferBuilder(64);
            var originOffset = b.CreateString(origin);

            b.StartTable(2);
            b.AddOffset(0, originOffset.Value, 0);
            b.AddInt(1, clampedPriority, 0);
            int register = b.EndTable();

            return FinishRequest(b, CommandRegister, register);
        }

        public static byte[] EncodeClear(int priority)
        {
            int clampedPriority = Math.Clamp(priority, MinPriority, MaxPriority);
            var b = new FlatBufferBuilder(32);

            b.StartTable(1);
            b.AddInt(0, clampedPriority, 0);
            int clear = b.EndTable();

            return FinishRequest(b, CommandClear, clear);
        }

        public static byte[] EncodeRawImage(byte[] rgb, int width, int height)
        {
            if (rgb.Length != width * height * 3)
            {
                throw new ArgumentException("RGB buffer length must equal width*height*3.");
            }

            var b = new FlatBufferBuilder(rgb.Length + 128);
            b.StartVector(1, rgb.Length, 1);
            b.Add(rgb);
            var data = b.EndVector();

            b.StartTable(3);
            b.AddOffset(0, data.Value, 0);
            b.AddInt(1, width, -1);
            b.AddInt(2, height, -1);
            int raw = b.EndTable();

            b.StartTable(3);
            b.AddByte(0, ImageTypeRawImage, 0);
            b.AddOffset(1, raw, 0);
            int image = b.EndTable();

            return FinishRequest(b, CommandImage, image);
        }

        private static byte[] FinishRequest(FlatBufferBuilder b, byte commandType, int commandOffset)
        {
            b.StartTable(2);
            b.AddByte(0, commandType, 0);
            b.AddOffset(1, commandOffset, 0);
            int request = b.EndTable();
            b.Finish(request);
            return b.SizedByteArray();
        }

        public static byte[] Frame(byte[] payload)
        {
            var framed = new byte[4 + payload.Length];
            framed[0] = (byte)(payload.Length >> 24);
            framed[1] = (byte)(payload.Length >> 16);
            framed[2] = (byte)(payload.Length >> 8);
            framed[3] = (byte)payload.Length;
            Buffer.BlockCopy(payload, 0, framed, 4, payload.Length);
            return framed;
        }

        public static int ReadBigEndianLength(byte[] prefix) =>
            (prefix[0] << 24) | (prefix[1] << 16) | (prefix[2] << 8) | prefix[3];

        public static Reply DecodeReply(byte[] body)
        {
            var bb = new ByteBuffer(body);
            var table = new Table(bb.GetInt(bb.Position) + bb.Position, bb);
            int o;
            string? error = (o = table.__offset(4)) != 0 ? table.__string(o + table.bb_pos) : null;
            int video = (o = table.__offset(6)) != 0 ? bb.GetInt(o + table.bb_pos) : -1;
            int registered = (o = table.__offset(8)) != 0 ? bb.GetInt(o + table.bb_pos) : -1;
            return new Reply(error, video, registered);
        }
    }

    /// <summary>
    /// Non-blocking TCP 19400 FlatBuffers streaming client with 1-slot mailbox, reply draining,
    /// liveness timeout, and clean priority release on standby/stop.
    /// </summary>
    public sealed class HyperHdrFlatBuffersClient : IDisposable
    {
        private const int ConnectTimeoutMs = 3000;
        private const int SendTimeoutMs = 2000;
        private const int LivenessMs = 3000;
        private const int MaxBackoffMs = 5000;
        private const int MaxReplyBytes = 64 * 1024;

        private readonly string _host;
        private readonly int _port;
        private readonly string _origin;
        private readonly int _priority;
        private readonly int _width;
        private readonly int _height;
        private readonly Action<string> _log;

        private readonly AutoResetEvent _wake = new AutoResetEvent(false);
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly object _stateLock = new object();

        private Thread? _sender;
        private Socket? _socket;
        private byte[]? _pendingFrame;
        private volatile bool _streamingAllowed = true;
        private int _generation;
        private long _sent;
        private long _replied;
        private long _waitingSinceTicks;
        private long _nextConnectTicks;
        private int _backoffMs = 1000;
        private volatile string? _dropReason;

        public HyperHdrFlatBuffersClient(
            string host,
            int port,
            string origin,
            int priority,
            int width,
            int height,
            Action<string> log)
        {
            _host = host;
            _port = port;
            _origin = origin;
            _priority = priority;
            _width = width;
            _height = height;
            _log = log;
        }

        public bool IsConnected => Volatile.Read(ref _socket) != null;

        public void Start()
        {
            _sender = new Thread(SenderLoop) { IsBackground = true, Name = "HyperHDR-FlatBuf" };
            _sender.Start();
        }

        public void SetStreamingEnabled(bool enabled)
        {
            _streamingAllowed = enabled;
            if (!enabled)
            {
                Interlocked.Exchange(ref _pendingFrame, null);
                Drop("streaming paused / standby");
            }
            else
            {
                ReconnectNow();
            }
        }

        public void ReconnectNow()
        {
            Interlocked.Exchange(ref _nextConnectTicks, 0);
            _wake.Set();
        }

        public void OfferRgbFrame(byte[] rgb)
        {
            if (!_streamingAllowed) return;
            Interlocked.Exchange(ref _pendingFrame, rgb);
            _wake.Set();
        }

        private void SenderLoop()
        {
            var token = _cts.Token;
            var handles = new[] { _wake, token.WaitHandle };

            while (!token.IsCancellationRequested)
            {
                try
                {
                    if (!_streamingAllowed)
                    {
                        if (_socket != null) CloseSocket();
                        WaitHandle.WaitAny(handles, 500);
                        continue;
                    }

                    if (_socket == null)
                    {
                        long wait = Interlocked.Read(ref _nextConnectTicks) - Environment.TickCount64;
                        if (wait > 0)
                        {
                            WaitHandle.WaitAny(handles, (int)Math.Min(wait, 1000));
                            continue;
                        }
                        Connect();
                        continue;
                    }

                    WaitHandle.WaitAny(handles, 500);
                    if (token.IsCancellationRequested) break;

                    string? reason;
                    bool stale;
                    lock (_stateLock)
                    {
                        reason = _dropReason;
                        stale = _sent > _replied && (Environment.TickCount64 - _waitingSinceTicks) > LivenessMs;
                    }
                    if (reason != null) { Drop(reason); continue; }
                    if (stale) { Drop($"no reply for {LivenessMs} ms"); continue; }

                    byte[]? rgb = Interlocked.Exchange(ref _pendingFrame, null);
                    if (rgb == null) continue;

                    Send(HyperHdrFlatBuffersProtocol.EncodeRawImage(rgb, _width, _height));
                }
                catch (Exception ex)
                {
                    if (token.IsCancellationRequested) break;
                    Drop(ex.Message);
                }
            }
        }

        private void Connect()
        {
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp)
            {
                NoDelay = true,
                SendTimeout = SendTimeoutMs
            };

            try
            {
                var task = socket.ConnectAsync(_host, _port);
                if (!task.Wait(ConnectTimeoutMs))
                {
                    throw new TimeoutException($"connect timed out after {ConnectTimeoutMs} ms");
                }
            }
            catch (Exception ex)
            {
                socket.Dispose();
                ScheduleReconnect((ex as AggregateException)?.InnerException?.Message ?? ex.Message);
                return;
            }

            int gen;
            lock (_stateLock)
            {
                gen = ++_generation;
                _sent = 0;
                _replied = 0;
                _dropReason = null;
                Volatile.Write(ref _socket, socket);
            }

            new Thread(() => ReaderLoop(socket, gen)) { IsBackground = true, Name = "HyperHDR-Reader" }.Start();
            Send(HyperHdrFlatBuffersProtocol.EncodeRegister(_origin, _priority));
            _log($"[HyperHdrFlatBuf] Connected to {_host}:{_port} (priority={_priority})");
        }

        private void Send(byte[] payload)
        {
            var socket = Volatile.Read(ref _socket) ?? throw new ObjectDisposedException(nameof(Socket));
            lock (_stateLock)
            {
                if (_sent == _replied) _waitingSinceTicks = Environment.TickCount64;
                _sent++;
            }
            socket.Send(HyperHdrFlatBuffersProtocol.Frame(payload));
        }

        private void ReaderLoop(Socket socket, int generation)
        {
            var prefix = new byte[4];
            try
            {
                while (true)
                {
                    ReadExactly(socket, prefix);
                    int len = HyperHdrFlatBuffersProtocol.ReadBigEndianLength(prefix);
                    if (len <= 0 || len > MaxReplyBytes) throw new InvalidOperationException($"invalid reply length {len}");

                    var body = new byte[len];
                    ReadExactly(socket, body);
                    var reply = HyperHdrFlatBuffersProtocol.DecodeReply(body);

                    lock (_stateLock)
                    {
                        if (generation != _generation) return;
                        _replied++;
                        _waitingSinceTicks = Environment.TickCount64;
                    }

                    Interlocked.Exchange(ref _backoffMs, 1000);
                    if (!string.IsNullOrEmpty(reply.Error))
                    {
                        _log($"[HyperHdrFlatBuf] Reply error: {reply.Error}");
                    }
                }
            }
            catch (Exception ex)
            {
                lock (_stateLock)
                {
                    if (generation != _generation) return;
                    _dropReason = ex.Message;
                }
                _wake.Set();
            }
        }

        private static void ReadExactly(Socket socket, byte[] buf)
        {
            int read = 0;
            while (read < buf.Length)
            {
                int n = socket.Receive(buf, read, buf.Length - read, SocketFlags.None);
                if (n == 0) throw new SocketException((int)SocketError.ConnectionReset);
                read += n;
            }
        }

        private void Drop(string reason)
        {
            lock (_stateLock) _generation++;
            CloseSocket();
            ScheduleReconnect(reason);
        }

        private void ScheduleReconnect(string reason)
        {
            int backoff = Volatile.Read(ref _backoffMs);
            Interlocked.Exchange(ref _nextConnectTicks, Environment.TickCount64 + backoff);
            Interlocked.Exchange(ref _backoffMs, Math.Min(backoff * 2, MaxBackoffMs));
            if (_streamingAllowed)
            {
                _log($"[HyperHdrFlatBuf] Disconnected ({reason}); retry in {backoff} ms");
            }
        }

        private void CloseSocket()
        {
            var socket = Interlocked.Exchange(ref _socket, null);
            if (socket == null) return;
            try
            {
                socket.Send(HyperHdrFlatBuffersProtocol.Frame(HyperHdrFlatBuffersProtocol.EncodeClear(_priority)));
            }
            catch { }
            try { socket.Shutdown(SocketShutdown.Both); } catch { }
            socket.Dispose();
        }

        public void Dispose()
        {
            _cts.Cancel();
            _wake.Set();
            _sender?.Join(ConnectTimeoutMs + 500);
            CloseSocket();
            _cts.Dispose();
            _wake.Dispose();
        }
    }
}
