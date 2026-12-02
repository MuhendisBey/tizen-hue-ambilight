# Tizen Hue Ambilight — Real-Time Hue Sync for Samsung Tizen 6.5

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](./LICENSE)
[![Platform: Tizen 6.5 / Chromium 85](https://img.shields.io/badge/Platform-Tizen%206.5%20%7C%20Chromium%2085-0ea5e9.svg)](#tested-hardware--requirements)
[![Control Plane: FastAPI + HyperHDR v22](https://img.shields.io/badge/Control%20Plane-FastAPI%20%2B%20HyperHDR%20v22-8b5cf6.svg)](#architecture-overview)
[![Hue: Entertainment API v2 (DTLS)](https://img.shields.io/badge/Hue-Entertainment%20API%20v2%20(DTLS)-f59e0b.svg)](#architecture-overview)
[![Release: v1.0.1](https://img.shields.io/badge/Release-v1.0.1-6366f1.svg)](./contracts/config-schema.json)

A production-grade, **zero-cloud Ambilight system** engineered for **Samsung Tizen 6.5** smart TVs (`Samsung 65QN90B`, ARMv7) — streaming 64×36 edge micro-frames directly from the TV's hardware video plane over **FlatBuffers** to a **Proxmox Docker LXC** (`HyperHDR v22` + `FastAPI`), with **Philips Hue Entertainment API v2** (`DTLS 1.2 / UDP 2100`), **Home Assistant Native WebSocket** control, and **Apple HomeKit / Siri** voice integration.

![Samsung Tizen 6.5 Hue Sync Ambilight](docs/images/banner.jpg)
*AI-generated conceptual render illustrating zero-cloud bias lighting driven in real time from on-TV hardware capture to Philips Hue Entertainment zones.*

> [!NOTE]
> **Public-Safe GitOps Design:** All documentation, examples, and bootstrap defaults in this repository use **RFC 5737** documentation IPs (`192.0.2.x`) and zero hardcoded secrets. Private LAN topology, SOPS/age-encrypted credentials, and Samsung DUID certificates live in a separate private sibling repository (`tizen-hue-ambilight-ops/`).
> Image based on AI is just for demonstration.

---

## Table of Contents

- [Key Features](#key-features)
- [Tested Hardware & Requirements](#tested-hardware--requirements)
- [Architecture Overview](#architecture-overview)
- [Quickstart & Portable Docker Builds](#quickstart--portable-docker-builds)
- [Configuration (`contracts/config-schema.json`)](#configuration-contractsconfig-schemajson)
- [Home Assistant & Apple HomeKit Integration](#home-assistant--apple-homekit-integration)
- [CI, Testing & Hygiene Audit](#ci-testing--hygiene-audit)
- [Project Structure & Documentation Index](#project-structure--documentation-index)
- [Security & Privacy Design](#security--privacy-design)
- [License](#license)

---

## Key Features

* **On-TV Hardware Capture (`tv-service/`, C# `tizen60`):** Pluggable `ICaptureBackend` supporting `ppi_hw` (`libvideoenhance.so`), `video_plane` (`libvideo-capture.so` 960×540 NV12), and `hybrid_auto` fallback—requiring zero external HDMI splitters or capture cards, so built-in TV apps (Netflix, YouTube, Stremio, Apple TV+) and HDMI 2.1 4K@120Hz VRR consoles all sync seamlessly.
* **Anti-Flash Stabilization Pipeline (`v1.0.1`):** Combines a 10-bit black-level crush floor, non-linear gamma correction, luminance-decoupled chroma solver, `EdgeTemporalFilter`, and `ExponentialInterpolator` to eliminate dark-scene strobe flashes and letterbox flicker while rendering zero-bleed `64x36` FlatBuffers micro-frames.
* **Headless HyperHDR v22 + FastAPI Control Plane (`server-stack/`):** Runs `HyperHDR v22` (with Black Border Detection and HDR Tone Mapping explicitly disabled for pre-processed TV frames) alongside a `FastAPI` Single Source of Truth (`Port 8765`) persisting `data/state.json` atomically and coordinating TV, UI, and Home Assistant WebSockets.
* **Instant Standby & Power Release:** `TvPowerMonitor` polls Samsung's local REST API (`http://127.0.0.1:8001/api/v2/`) with a 1-second cache. When the TV enters standby or Ambilight is toggled off, `control-service` immediately disables HyperHDR `LEDDEVICE` to release the Hue Bridge DTLS stream.
* **D-Pad TV Settings Panel (`tv-ui/`, `.wgt`):** Chromium 85–compatible (`es2019` IIFE) Tizen web UI featuring live telemetry, hardware parity hints (`ceil(N / 2)` cycles), and an `AppControl` watchdog that wakes `tv-service` on launch—packaged standalone or merged into `TizenHueSyncHybrid.wgt`.
* **Home Assistant & Siri Voice Control (`ha-package/`):** Native WebSocket bridge (`/api/websocket`) synchronizing switches, brightness, smoothing, and edge modes with an Apple HomeKit template switch for Siri control.

---

## Tested Hardware & Requirements

| Component | Verified Specification / Target | Notes |
| :--- | :--- | :--- |
| **Smart TV** | Samsung 65QN90B (`Tizen 6.5`, ARMv7, Chromium 85) | `tizen60` TFM (`Tizen.NET.Sdk/1.1.9`), `GCLatencyMode.Batch` |
| **Server Host** | Proxmox Docker LXC (Debian / Ubuntu) | Runs `hyperhdr` (`8090`, `19400`) & `control-service` (`8765`) |
| **Lighting** | Philips Hue Bridge (Entertainment API v2) | Streamed via `HueStream` over `DTLS 1.2 / UDP 2100` |
| **Smart Home** | Home Assistant OS (Native WebSocket API) | Package in [`ha-package/tizen_hue_sync.yaml`](ha-package/tizen_hue_sync.yaml) |
| **Build Toolchain** | Docker Buildx (`# syntax=docker/dockerfile:1.7`) | Zero host `.NET`, `Node`, or `Python` installation required |

---

## Architecture Overview

```mermaid
flowchart LR
    TV["Samsung 65QN90B (Tizen 6.5)<br/>tv-service (.tpk) + tv-ui (.wgt)"]
    CTRL["control-service (FastAPI :8765)<br/>SSOT State + WS Hub"]
    HHDR["HyperHDR v22 (:8090 / :19400)<br/>FlatBuffers Receiver"]
    HUE["Philips Hue Bridge<br/>Entertainment API v2 (DTLS :2100)"]
    HA["Home Assistant OS (:8123)<br/>Native WS + HomeKit / Siri"]

    TV -->|"FlatBuffers 64x36 (TCP :19400)"| HHDR
    TV <-->|"Config & Telemetry (/ws/tv, /ws/ui)"| CTRL
    CTRL <-->|"JSON-RPC (LEDDEVICE, scaleOutput, smoothing)"| HHDR
    HHDR -->|"HueStream DTLS (UDP :2100)"| HUE
    HA <-->|"Native WebSocket (/api/websocket)"| CTRL
```

1. **`contracts/config-schema.json`** — Shared JSON Schema contract enforced across `server-stack`, `tv-service`, `tv-ui`, and Home Assistant.
2. **`tv-service/`** — Captures edge regions, applies the 10-bit stabilization pipeline, and streams `64x36` FlatBuffers frames to HyperHDR (`Priority 150`).
3. **`server-stack/`** — `control-service` (`FastAPI`) + `hyperhdr` (`v22`) orchestrated via [`server-stack/docker-compose.yml`](server-stack/docker-compose.yml).
4. **`tv-ui/`** — Vite + TypeScript D-Pad settings interface bundled for Tizen `file://` execution.
5. **`ha-package/`** — Ready-to-import Home Assistant helpers and Apple HomeKit switch definitions.

See [docs/architecture.md](docs/architecture.md), [docs/architectural_decisions.md](docs/architectural_decisions.md), and [docs/ARCHITECTURE_ROADMAP.md](docs/ARCHITECTURE_ROADMAP.md) for deep technical details.

---

## Quickstart & Portable Docker Builds

All build and test toolchains run inside multi-stage Dockerfiles — no host `.NET`, `Node`, or `Python` installation is required:

```bash
# 1. Run control-service pytest suite & build non-root runtime image
docker buildx build --target test -f server-stack/control-service/Dockerfile .
docker buildx build --target runtime -t tizen-hue-control-service:v1.0.1 -f server-stack/control-service/Dockerfile .

# 2. Build HyperHDR v22 headless runtime image
docker buildx build -t tizen-hue-hyperhdr:v1.0.1 server-stack/hyperhdr

# 3. Run C# xUnit + Vitest + Chromium 85 bundle audit & export unsigned .tpk/.wgt
docker buildx build --target artifacts --output type=local,dest=./dist/tv -f docker/tv-builder.Dockerfile .
```

To override the default RFC 5737 endpoint (`192.0.2.10`) at build time for your LAN:

```bash
docker buildx build \
  --build-arg CONTROL_HOST=192.0.2.10 \
  --build-arg VITE_CONTROL_URL=http://192.0.2.10:8765 \
  --target artifacts --output type=local,dest=./dist/tv -f docker/tv-builder.Dockerfile .
```

For full Proxmox LXC + Samsung Developer Mode deployment instructions, see [docs/deployment.md](docs/deployment.md).

---

## Configuration (`contracts/config-schema.json`)

| Field | Type / Range | Default | Description |
| :--- | :--- | :--- | :--- |
| `enabled` | `boolean` | `true` | Master Ambilight switch; `false` halts capture and releases HyperHDR `LEDDEVICE` |
| `capture_backend` | `ppi_hw \| video_plane \| hybrid_auto` | `ppi_hw` | Hot-swappable TV capture backend strategy |
| `edge_mode` | `vertical_bars \| three_sided_gradient \| full_perimeter` | `vertical_bars` | Edge sampling topology matching physical Hue light placement |
| `edge_distribution` | `{left, top, right, bottom}` (`0..12`) | `4-0-4-0` | Per-edge zone count (supports asymmetric layouts) |
| `edge_inset_percent` | `{horizontal, vertical}` (`1..25`) | `10 / 8` | Bezel and letterbox margin inset percentage |
| `custom_points` | `[{x, y, weight}] \| null` | `null` | Optional v2.0 visual calibration point overrides |
| `brightness` | `integer` (`10..100`) | `85` | Mapped to HyperHDR JSON-RPC `adjustment.scaleOutput` |
| `gamma` | `number` (`1.0..2.8`) | `1.45` | Non-linear gamma exponent applied in `tv-service` 10-bit pipeline |
| `black_crush_threshold` | `integer` (`0..80`) | `12` | 8-bit equivalent floor below which dark-scene noise snaps to `(0,0,0)` |
| `smoothing_ms` | `integer` (`50..400`) | `260` | Temporal smoothing window pushed to HyperHDR (`smoothing.all`) |
| `auto_release_on_standby` | `boolean` | `true` | Automatically pauses capture and releases Hue DTLS on TV standby |

---

## Home Assistant & Apple HomeKit Integration

Import [`ha-package/tizen_hue_sync.yaml`](ha-package/tizen_hue_sync.yaml) into Home Assistant and configure `HA_WS_URL` + `HA_TOKEN` in your `.env` (see [`.env.example`](.env.example)).

* **Two-Way Native WebSocket Sync:** `control-service` connects directly to Home Assistant's `/api/websocket` endpoint — updates from the TV D-Pad UI, Home Assistant dashboard, or Apple HomeKit stay synchronized in real time.
* **Siri / Apple HomeKit:** Exposes a template switch (`TV Ambilight`) ready for HomeKit bridge pairing.

---

## CI, Testing & Hygiene Audit

GitHub Actions ([`.github/workflows/ci.yml`](.github/workflows/ci.yml)) automatically verifies every push and pull request to `main` across three jobs:

1. **`hygiene-audit`** — Scans every Git-tracked file for secret prefixes, JWT headers, age public keys, and RFC 1918 LAN IPs (`192.168.x.x`, `10.x.x.x`, `172.16-31.x.x`).
2. **`control-service-docker`** — Runs the `pytest` suite inside `server-stack/control-service/Dockerfile` and verifies no `.env` is baked into the runtime image.
3. **`tv-artifacts-docker`** — Runs C# `xUnit` tests, `Vitest` + Chromium 85 bundle checks, and builds unsigned `.tpk`/`.wgt` artifacts via `docker/tv-builder.Dockerfile`.

---

## Project Structure & Documentation Index

```text
tizen-hue-ambilight/
├── .github/workflows/ci.yml            # CI: hygiene audit, Docker pytest, xUnit/Vitest & artifacts
├── .env.example                        # Public-safe environment template (RFC 5737 defaults)
├── AGENTS.md                           # Engineering invariants & Tizen/HyperHDR constraints
├── LICENSE                             # MIT License
├── contracts/
│   └── config-schema.json              # Single Source of Truth JSON Schema
├── docker/
│   └── tv-builder.Dockerfile           # Portable BuildKit builder for .tpk & .wgt
├── docs/
│   ├── architecture.md                 # C4 architecture & sequence diagrams
│   ├── architectural_decisions.md      # ADRs (Tizen 6.5, HyperHDR v22, FlatBuffers)
│   ├── ARCHITECTURE_ROADMAP.md         # v2.0 visual calibration & roadmap
│   ├── deployment.md                   # Proxmox LXC + Samsung Developer Mode guide
│   └── images/banner.jpg               # Repository hero banner
├── ha-package/
│   └── tizen_hue_sync.yaml             # Home Assistant helpers & HomeKit switch
├── server-stack/
│   ├── docker-compose.yml              # HyperHDR + control-service stack
│   ├── hyperhdr/                       # Headless HyperHDR v22 image & config
│   └── control-service/                # FastAPI SSOT orchestrator, WS hub & pytest suite
├── tv-service/
│   ├── TizenHueSync.csproj             # .NET tizen60 background service
│   ├── src/                            # Capture backends, 10-bit pipeline, FlatBuffers client
│   └── tests/                          # xUnit test suite
└── tv-ui/
    ├── vite.config.ts                  # ES2019 / Chromium 85 IIFE Vite configuration
    ├── src/                            # D-Pad navigator, API client & Tizen settings UI
    └── tests/                          # Vitest unit suite
```

---

## Security & Privacy Design

* **Zero Secrets & Zero RFC 1918 IPs:** All tracked files use RFC 5737 documentation IPs (`192.0.2.x`) and placeholder tokens (`YOUR_HA_LONG_LIVED_TOKEN_HERE`), enforced automatically by CI.
* **Double-Layered Exclusions:** [`.gitignore`](.gitignore) and [`.dockerignore`](.dockerignore) stay synchronized to exclude `.env`, `settings.yaml`, `secrets.env*`, `*.p12`, `profiles.xml`, and runtime databases from both Git and Docker build contexts.
* **Non-Root Runtime:** `control-service` runs as an unprivileged container user with zero embedded secrets.

---

## License

Licensed under the [MIT License](./LICENSE).
