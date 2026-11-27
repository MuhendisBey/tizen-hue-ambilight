using System;
using System.Runtime.InteropServices;

namespace TizenHueSync.Capture
{
    public sealed class VideoPlaneFrame
    {
        public int ReturnCode { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public int YStride { get; set; }
        public int CStride { get; set; }
        public byte[]? YPlane { get; set; }
        public byte[]? CPlane { get; set; }
        public string? Error { get; set; }
    }

    /// <summary>
    /// Native P/Invoke ABI contract for libvideo-capture.so.0.1.0 (secvideo_api_capture_video_main).
    /// Layout verified against RitwickVerma/TizenAmbilight and Samsung Tizen.TV.System.ContentAnalysis.dll:
    ///   +0x00 u32 uYSize      +0x04 u32 uCSize    +0x08 int ret_width   +0x0c int ret_height
    ///   +0x10 ptr pYAddr      +0x14 ptr pCAddr    +0x18 int no_lock_no_copy
    ///   +0x1c u32 color_format                    +0x20 u32 protected_on
    ///   +0x24 u32 capt_3dmod  +0x28 u32 ret_interlaced  +0x2c u32 ret_y_pitch
    ///   +0x30 u32 ret_c_pitch +0x34 u64 timestamp_nsec
    /// </summary>
    public sealed class LibVideoCapture : IDisposable
    {
        public const string LibraryName = "libvideo-capture.so.0.1.0";
        public const string SymbolName = "secvideo_api_capture_video_main";
        public const int PlaneW = 960;
        public const int PlaneH = 540;
        public const int YBytes = PlaneW * PlaneH;
        public const int CBytes = YBytes / 2;

        private const int StructBytes = 256;
        private const int OffYSize = 0x00;
        private const int OffCSize = 0x04;
        private const int OffRetWidth = 0x08;
        private const int OffRetHeight = 0x0c;
        private const int OffYAddr = 0x10;
        private const int OffCAddr = 0x14;
        private const int OffColorFormat = 0x1c;
        private const int OffYPitch = 0x2c;
        private const int OffCPitch = 0x30;

        private const int RTLD_LAZY = 0x00001;
        private const int RTLD_NOW = 0x00002;

        [DllImport("libdl.so.2", EntryPoint = "dlopen", CharSet = CharSet.Ansi)]
        private static extern IntPtr dlopen(string filename, int flags);

        [DllImport("libdl.so.2", EntryPoint = "dlsym", CharSet = CharSet.Ansi)]
        private static extern IntPtr dlsym(IntPtr handle, string symbol);

        [DllImport("libdl.so.2", EntryPoint = "dlerror")]
        private static extern IntPtr dlerror();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int CaptureVideoMainDelegate(int reqW, int reqH, IntPtr param);

        private IntPtr _lib = IntPtr.Zero;
        private IntPtr _param = IntPtr.Zero;
        private IntPtr _bufY = IntPtr.Zero;
        private IntPtr _bufC = IntPtr.Zero;
        private CaptureVideoMainDelegate? _captureFn;
        private readonly byte[] _yManaged = new byte[YBytes];
        private readonly byte[] _cManaged = new byte[CBytes];

        public bool IsLoaded => _captureFn != null;

        public bool TryLoad(out string? error)
        {
            error = null;
            if (IsLoaded) return true;

            try
            {
                dlerror();
                _lib = dlopen(LibraryName, RTLD_NOW);
                if (_lib == IntPtr.Zero) _lib = dlopen(LibraryName, RTLD_LAZY);
                if (_lib == IntPtr.Zero) _lib = dlopen("/usr/lib/" + LibraryName, RTLD_LAZY);
                if (_lib == IntPtr.Zero)
                {
                    IntPtr errPtr = dlerror();
                    error = $"dlopen({LibraryName}) failed: {(errPtr != IntPtr.Zero ? Marshal.PtrToStringAnsi(errPtr) : "not found")}";
                    return false;
                }

                IntPtr sym = dlsym(_lib, SymbolName);
                if (sym == IntPtr.Zero)
                {
                    error = $"dlsym({SymbolName}) failed";
                    return false;
                }

                _param = Marshal.AllocHGlobal(StructBytes);
                _bufY = Marshal.AllocHGlobal(YBytes);
                _bufC = Marshal.AllocHGlobal(CBytes);
                if (_param == IntPtr.Zero || _bufY == IntPtr.Zero || _bufC == IntPtr.Zero)
                {
                    error = "Failed to allocate unmanaged NV12 capture buffers";
                    Dispose();
                    return false;
                }

                for (int i = 0; i < StructBytes; i++) Marshal.WriteByte(_param, i, 0);
                Marshal.WriteInt32(_param, OffYSize, YBytes);
                Marshal.WriteInt32(_param, OffCSize, CBytes);
                Marshal.WriteIntPtr(_param, OffYAddr, _bufY);
                Marshal.WriteIntPtr(_param, OffCAddr, _bufC);
                Marshal.WriteInt32(_param, OffColorFormat, 0);

                _captureFn = Marshal.GetDelegateForFunctionPointer<CaptureVideoMainDelegate>(sym);
                return true;
            }
            catch (Exception ex)
            {
                error = $"{ex.GetType().Name}: {ex.Message}";
                Dispose();
                return false;
            }
        }

        public VideoPlaneFrame CaptureFrame()
        {
            if (_captureFn == null)
            {
                return new VideoPlaneFrame { ReturnCode = -95, Error = "libvideo-capture not loaded" };
            }

            try
            {
                int rc = _captureFn(PlaneW, PlaneH, _param);
                if (rc != 0)
                {
                    return new VideoPlaneFrame { ReturnCode = rc };
                }

                int w = Marshal.ReadInt32(_param, OffRetWidth);
                int h = Marshal.ReadInt32(_param, OffRetHeight);
                int yp = Marshal.ReadInt32(_param, OffYPitch);
                int cp = Marshal.ReadInt32(_param, OffCPitch);

                int safeW = (w >= 64 && w <= PlaneW) ? w : PlaneW;
                int safeH = (h >= 64 && h <= PlaneH) ? h : PlaneH;

                Marshal.Copy(_bufY, _yManaged, 0, YBytes);
                Marshal.Copy(_bufC, _cManaged, 0, CBytes);

                return new VideoPlaneFrame
                {
                    ReturnCode = 0,
                    Width = safeW,
                    Height = safeH,
                    YStride = (yp >= safeW && yp <= PlaneW) ? yp : safeW,
                    CStride = (cp >= safeW && cp <= PlaneW) ? cp : safeW,
                    YPlane = _yManaged,
                    CPlane = _cManaged
                };
            }
            catch (Exception ex)
            {
                return new VideoPlaneFrame { ReturnCode = -95, Error = ex.Message };
            }
        }

        public void Dispose()
        {
            _captureFn = null;
            if (_param != IntPtr.Zero) { Marshal.FreeHGlobal(_param); _param = IntPtr.Zero; }
            if (_bufY != IntPtr.Zero) { Marshal.FreeHGlobal(_bufY); _bufY = IntPtr.Zero; }
            if (_bufC != IntPtr.Zero) { Marshal.FreeHGlobal(_bufC); _bufC = IntPtr.Zero; }
            _lib = IntPtr.Zero;
        }
    }
}
