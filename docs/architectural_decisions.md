# Architectural Decision Records (ADRs)

## ADR-001: Decoupled Monorepo Layout (`contracts/`, `server-stack/`, `tv-service/`, `tv-ui/`) + Sibling `-ops` Repo
- **Context:** The system spans three distinct runtimes (Python FastAPI + HyperHDR on Proxmox LXC, C# `.NET tizen60` on Samsung Tizen 6.5, and TypeScript/Vite Chromium 85 `.wgt`) plus private SOPS/age credentials and Samsung DUID certificates.
- **Rejected Alternatives:** Putting `.tpk`/`.wgt`/server code into 4 separate Git repos (high schema drift risk) or embedding `-ops` secrets as a Git submodule (submodule `.gitmodules` leaks private paths and causes `detached HEAD` friction).
- **Decision:** Keep all public source and shared `contracts/config-schema.json` in `tizen-hue-ambilight/`, and isolate all secrets/IPs/signing profiles in an independent sibling `tizen-hue-ambilight-ops/` repo inside a non-Git umbrella folder.
- **Consequences:** Single atomic schema updates across all 3 runtimes with zero risk of leaking private homelab IPs or Samsung `.p12` certificates.

## ADR-002: `tizen60` TargetFramework via `Tizen.NET.Sdk/1.1.9` Instead of `net6.0-tizen`
- **Context:** The target TV is a **2022 Samsung 65QN90B** running **Tizen 6.5**.
- **Rejected Alternatives:** Using `net6.0-tizen6.5` or `net8.0-tizen` TFMs.
- **Decision:** Target `<TargetFramework>tizen60</TargetFramework>` with `Tizen.NET.Sdk/1.1.9` and set `GCSettings.LatencyMode = GCLatencyMode.Batch` programmatically in `Program.Main()`.
- **Consequences:** Upstream `exzos28/tizen-os-ambilight` verified that `net6.0-tizen*` requires Tizen 8.0+ runtimes and silently fails to start on 2022 Tizen 6.5/7.0 TVs, and Tizen's `dotnet-launcher` ignores `.runtimeconfig.json`.

## ADR-003: Strategy + Factory Pattern for `ICaptureBackend` (`ppi_hw`, `video_plane`, `hybrid_auto`)
- **Context:** `libvideoenhance.so` (`ppi_hw`) works with standard public certificates and under DRM, whereas `libvideo-capture.so` (`video_plane`, `960x540` NV12) offers full-frame HDR capture on compatible certificates/firmwares but fails on DRM (`rc=-4`).
- **Rejected Alternatives:** Hardcoding `ppi_hw` directly inside the capture loop.
- **Decision:** Abstract capture behind `ICaptureBackend` with `CaptureBackendFactory` and `FallbackCaptureBackend` (Chain of Responsibility), allowing runtime hot-swapping via `contracts/config-schema.json`.
- **Consequences:** Phase v1.5 can activate full `video_plane` PQ/BT.2020 capture with zero changes to `control-service`, `tv-ui`, `EdgeFrameRenderer`, or `HyperHdrFlatBuffersClient`.

## ADR-004: Bidirectional Home Assistant Native WebSocket Bridge (No MQTT Broker)
- **Context:** Home Assistant and `control-service` run on the same Proxmox LAN and need sub-second two-way synchronization plus Apple HomeKit exposure.
- **Rejected Alternatives:** Deploying an additional Mosquitto MQTT broker container solely for Ambilight toggles.
- **Decision:** Connect directly to Home Assistant's native WebSocket API (`ws://<HA_IP>:8123/api/websocket`) for event subscription and service calls, plus REST `POST /api/states/sensor.tizen_hue_sync_status` for rich telemetry attributes, with echo-loop suppression.
- **Consequences:** Keeps `server-stack` footprint under `96 MB` for `control-service` and eliminates broker maintenance.

## ADR-005: Portable Multi-Stage Docker Builds for All 3 Sub-Projects
- **Context:** Developer workstations (e.g., macOS Apple Silicon) may lack `.NET` SDKs, modern Node.js toolchains, or Linux `tizen-core` binaries.
- **Rejected Alternatives:** Requiring host-installed `.NET 8`, `Node 20+`, and Python virtualenvs on every contributor machine.
- **Decision:** Containerize test and build stages for `control-service`, `hyperhdr`, `tv-service`, and `tv-ui` using `# syntax=docker/dockerfile:1.7` multi-stage Dockerfiles.
- **Consequences:** Reproducible builds and deterministic CI/local verification via `docker buildx build`.
