using System;
using System.Runtime.InteropServices;

namespace TizenHueSync.Capture
{
    [StructLayout(LayoutKind.Sequential)]
    public struct VEPPIRgbMeasureInfo
    {
        public int measureBlockCnt;
        public int measureBlockWidth;
        public int measureBlockHeight;
        public int measureDelay;
        public int measureFullWidth;
        public int measureFullHeight;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct VEPPIRgbMeasure
    {
        public int mean_R;
        public int mean_G;
        public int mean_B;
        public int lowInputLagOnOff;
    }

    /// <summary>
    /// Native P/Invoke wrapper for libvideoenhance.so (Samsung PPI RGB measurement block).
    /// Adapted from exzos28/tizen-os-ambilight with RTLD_NOW loading and multi-firmware symbol probing.
    /// </summary>
    public sealed class LibVideoEnhance : IDisposable
    {
        private const string LibraryName = "libvideoenhance.so";
        private const int RTLD_NOW = 2;

        [DllImport("libdl.so.2", EntryPoint = "dlopen", CharSet = CharSet.Ansi)]
        private static extern IntPtr dlopen(string filename, int flags);

        [DllImport("libdl.so.2", EntryPoint = "dlerror")]
        private static extern IntPtr dlerror();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int GetConditionDelegate(out VEPPIRgbMeasureInfo info);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int SetPositionDelegate(int idx, int x, int y);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int GetPixelDelegate(int idx, out VEPPIRgbMeasure info);

        private IntPtr _lib = IntPtr.Zero;
        private GetConditionDelegate? _getCondition;
        private SetPositionDelegate? _setPosition;
        private GetPixelDelegate? _getPixel;

        public bool IsLoaded => _getCondition != null && _setPosition != null && _getPixel != null;

        public bool TryLoad(out string? error)
        {
            error = null;
            if (IsLoaded) return true;

            try
            {
                dlerror();
                _lib = dlopen(LibraryName, RTLD_NOW);
                if (_lib == IntPtr.Zero)
                {
                    IntPtr errPtr = dlerror();
                    string? dlopenError = errPtr != IntPtr.Zero ? Marshal.PtrToStringAnsi(errPtr) : null;
                    try
                    {
                        NativeLibrary.Free(NativeLibrary.Load(LibraryName));
                        error = $"dlopen(RTLD_NOW) failed: {dlopenError ?? "unknown"} (lazy load succeeded; unresolved symbol)";
                    }
                    catch (Exception ex)
                    {
                        error = dlopenError ?? ex.Message;
                    }
                    return false;
                }

                _getCondition = ResolveFirst<GetConditionDelegate>(_lib,
                    "ppi_ve_get_rgb_measure_condition",
                    "ve_get_rgb_measure_condition",
                    "cs_ve_get_rgb_measure_condition");

                _setPosition = ResolveFirst<SetPositionDelegate>(_lib,
                    "ppi_ve_set_rgb_measure_position",
                    "ve_set_rgb_measure_position",
                    "cs_ve_set_rgb_measure_position");

                _getPixel = ResolveFirst<GetPixelDelegate>(_lib,
                    "ppi_ve_get_rgb_measure_pixel",
                    "ve_get_rgb_measure_pixel",
                    "cs_ve_get_rgb_measure_pixel");

                if (!IsLoaded)
                {
                    error = "Missing libvideoenhance.so symbols:" +
                            (_getCondition == null ? " get_rgb_measure_condition" : "") +
                            (_setPosition == null ? " set_rgb_measure_position" : "") +
                            (_getPixel == null ? " get_rgb_measure_pixel" : "");
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                error = $"{ex.GetType().Name}: {ex.Message}";
                return false;
            }
        }

        public int GetCondition(out VEPPIRgbMeasureInfo info)
        {
            if (_getCondition == null)
            {
                info = default;
                return -95;
            }
            return _getCondition(out info);
        }

        public int SetPosition(int slotIdx, int x, int y)
        {
            if (_setPosition == null) return -95;
            return _setPosition(slotIdx, x, y);
        }

        public int GetPixel(int slotIdx, out VEPPIRgbMeasure pixel)
        {
            if (_getPixel == null)
            {
                pixel = default;
                return -95;
            }
            return _getPixel(slotIdx, out pixel);
        }

        private static T? ResolveFirst<T>(IntPtr lib, params string[] names) where T : Delegate
        {
            foreach (string name in names)
            {
                if (NativeLibrary.TryGetExport(lib, name, out IntPtr addr))
                {
                    return Marshal.GetDelegateForFunctionPointer<T>(addr);
                }
            }
            return null;
        }

        public void Dispose()
        {
            _getCondition = null;
            _setPosition = null;
            _getPixel = null;
            _lib = IntPtr.Zero;
        }
    }
}
