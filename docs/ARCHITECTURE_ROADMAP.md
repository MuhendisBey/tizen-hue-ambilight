# Architectural Roadmap — Tizen Hue Sync Ambilight

> **Baseline:** `v1.0` targets the **Samsung 65QN90B** (Tizen 6.5, ARMv7, Chromium 85) paired with a Proxmox Docker LXC (`control-service` + `hyperhdr`), Home Assistant Native WebSocket API, and Philips Hue Entertainment API v2 (DTLS 1.2 / UDP `2100`).

v1.0 ships lean and deterministic, while keeping `ICaptureBackend`, `contracts/config-schema.json` (`custom_points`), and the FastAPI REST/WebSocket control plane Open/Closed-ready for all post-v1.0 phases below.

---

## Phase v1.5 — Full `VideoPlaneCaptureBackend` ("Ritwick" Method) Activation

### Objective
Enable full-frame `960x540` NV12 video-plane capture via `libvideo-capture.so.0.1.0` (`secvideo_api_capture_video_main`) as an optional high-density backend alongside `ppi_hw`, with seamless automatic DRM fallback via `FallbackCaptureBackend` (`hybrid_auto`).

### Planned Implementation Scope
1. **NV12 Subsampled Perimeter Zone Averager (`INv12ZoneSampler`):**
   - Average `Y`, `U`, `V` per border zone (stride 3 subsampling across `8%` border bands) in YUV space *before* color matrix evaluation — running the matrix once per zone instead of 518,400 pixels.
   - Support pillarbox/letterbox bar detection (`DetectActiveAreaX` / `DetectActiveArea`) with hysteresis so 2.39:1 cinema bars do not starve top/bottom gradient zones.
2. **SMPTE ST 2084 (PQ) HDR10 + BT.2020-to-BT.709 Pipeline (`IPqHdrToneMapper`):**
   - Matrix in the PQ code domain (`BT.2020` non-constant-luminance), tone-map scalar luminance `L0` via a 256-entry `PqToSdr` LUT (default `203` nits diffuse white reference), and scale `R/G/B` uniformly by `k = T[L0] / L0` to avoid per-channel hue distortion.
   - Apply linear-light `BT.2020 -> BT.709` soft gamut mapping (desaturating out-of-gamut channels toward luminance instead of hard-clamping).
   - Quantized 2-second EMA median-luma adaptive scene gamma (`MedianLuma` 64-bin histogram).
3. **Device Qualification & Activation:**
   - Sign `.tpk` with a Partner-level Samsung DUID certificate on `Samsung 65QN90B` (Tizen 6.5) and verify `secvideo_api_capture_video_main` chroma spread and `rc=-4` DRM behavior.
   - Activate at runtime with zero code changes to orchestration or UI via `PATCH /api/v1/config {"capture_backend": "hybrid_auto"}`.

---

## Phase v2.0 — Interactive Visual Calibration Studio (Web / Companion GUI)

### Objective
Deliver a browser-based companion calibration studio served from `control-service` (or standalone web client) without bloating the TV-resident `.wgt` widget (`tv-ui`).

### Planned Capabilities
1. **Graphic Equalizer-Style Spatial Point & Gain Editor:**
   - Interactive `16:9` TV screen canvas where users drag-and-drop individual sampling points anywhere on screen, add/remove points visually, and tune per-point gain/weight sliders (`0.1 .. 2.0`) like bands on a graphic audio equalizer.
   - Live display of hardware 2-slot cycle count `ceil(N / 2)` and theoretical FPS (`1000 / (20 * ceil(N / 2))`).
   - Serializes directly into `contracts/config-schema.json`'s `custom_points` array (`[{"x": ..., "y": ..., "weight": ...}]`) via `PATCH /api/v1/config`, automatically engaging `CustomPointsStrategy` inside `tv-service`.
2. **Photoshop-Style Color Space & Tone-Curve Editor:**
   - Interactive spline editor for RGB channel transfer curves, luminance response curve, shadow chroma fade band (`ChromaFadeLo..ChromaFadeHi`), black-crush floor visualizer, and `BT.2020 -> BT.709` gamut tuner.
3. **Live Telemetry & Virtual Frame Inspector:**
   - Real-time WebSocket stream rendering the live `64x36` `EdgeFrameRenderer` buffer alongside individual point RGB swatches and Hue Entertainment 3D `(X, Y, Z)` zone previews.

---

## Phase v2.1 — Scene & Content Auto-Profiles

### Objective
Eliminate manual toggling between movie watching and console gaming on the **Samsung 65QN90B**.

### Planned Capabilities
- **Profile Presets:**
  - **Cinema Profile:** Higher `black_crush_threshold` (`22–28`), higher `smoothing_ms` (`200–250 ms`), `three_sided_gradient` or `full_perimeter` density.
  - **Gaming / Xbox Profile:** Low `smoothing_ms` (`60–80 ms`), `4–6` sampling points (`2–3` hardware cycles -> `~16.6–25 FPS` in `ppi_hw`), crisp response.
- **Trigger Mechanism:**
  - Home Assistant automation listening to `media_player` source / `game_mode` attributes and calling `PATCH /api/v1/config` on `control-service`.
