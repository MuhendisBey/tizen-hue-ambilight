using System;

namespace TizenHueSync.Capture
{
    /// <summary>
    /// Factory resolving runtime capture backend selection ("ppi_hw" | "video_plane" | "hybrid_auto").
    /// </summary>
    public static class CaptureBackendFactory
    {
        public static ICaptureBackend Create(string backendName, Action<string> log)
        {
            string normalized = (backendName ?? "ppi_hw").Trim().ToLowerInvariant();
            return normalized switch
            {
                "video_plane" => new VideoPlaneCaptureBackend(log),
                "hybrid_auto" => new FallbackCaptureBackend(
                    new VideoPlaneCaptureBackend(log),
                    new PpiHardwareCaptureBackend(log),
                    log),
                _ => new PpiHardwareCaptureBackend(log),
            };
        }
    }
}
