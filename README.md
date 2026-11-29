# Samsung Tizen 6.5 Hue Sync Ambilight (`Samsung 65QN90B`)

Production-grade, dual-repo GitOps Ambilight system targeting the **Samsung 65QN90B** (`Tizen 6.5`, ARMv7, `Chromium 85`), powered by a Proxmox Docker LXC control plane (`FastAPI` + `HyperHDR` v22), **Home Assistant Native WebSocket API**, and **Philips Hue Entertainment API v2** (`DTLS 1.2 / UDP 2100`).

> [!NOTE]
> All documentation, examples, and bootstrap defaults use **RFC 5737** documentation IPs (`192.0.2.x`) and zero hardcoded secrets. Private topology, SOPS/age encrypted credentials, and Samsung DUID certificates live in the sibling `tizen-hue-ambilight-ops/` repository.

---

## Architecture Overview

1. **`contracts/config-schema.json`** — Single Source of Truth JSON Schema shared by all 3 sub-projects.
2. **`server-stack/`** — Proxmox Docker LXC stack:
   - `hyperhdr`: Headless `HyperHDR v22` receiving `64x36` FlatBuffers over `TCP 19400` and driving Philips Hue Bridge via `HueStream` DTLS (`UDP 2100`), with Black Border Detection & HDR Tone Mapping explicitly disabled.
   - `control-service`: FastAPI SSOT orchestrator (`Port 8765`) persisting `data/state.json` atomically, bridging Home Assistant Native WebSocket (`/api/websocket`), managing TV & UI WebSockets (`/ws/tv`, `/ws/ui`), and releasing HyperHDR `LEDDEVICE` priority on standby.
3. **`tv-service/`** — Tizen 6.5 background service (`tizen60` TFM) featuring pluggable `ICaptureBackend` (`ppi_hw`, `video_plane`, `hybrid_auto`), strategy-driven edge sampling (`vertical_bars`, `three_sided_gradient`, `full_perimeter`, `custom_points`), 10-bit black-level crush + gamma + chroma-weighted bar aggregation, zero-bleed `64x36` renderer, zero-dependency `MiniJson`, and 1s-cached standby detection (`http://127.0.0.1:8001/api/v2/`).
4. **`tv-ui/`** — Tizen 6.5 Chromium 85 `.wgt` (`TizenAmbiU.SettingsUI`) D-Pad settings panel with ES2019 IIFE bundle compatibility, live hardware parity hint (`ceil(N / 2)` cycles), and `AppControl` watchdog wake-up (`command=start`). Shipped standalone or merged with `tv-service` into unified `TizenHueSyncHybrid.wgt`.
5. **`ha-package/tizen_hue_sync.yaml`** — Ready-to-import Home Assistant helpers + Apple HomeKit / Siri template switch.

---

## Portable Multi-Stage Docker Build & Test

All build and test toolchains run inside multi-stage Dockerfiles (`# syntax=docker/dockerfile:1.7`) — no host `.NET`, `Node`, or `Python` installation required:

```bash
# 1. Run control-service pytest suite & build non-root runtime image
docker buildx build --target test -f server-stack/control-service/Dockerfile .
docker buildx build --target runtime -t tizen-hue-control-service:v0.1.0 -f server-stack/control-service/Dockerfile .

# 2. Build HyperHDR v22 headless runtime image
docker buildx build -t tizen-hue-hyperhdr:v0.1.0 server-stack/hyperhdr

# 3. Run C# xUnit + Vitest + Chromium 85 bundle audit & export .tpk/.wgt
docker buildx build --target artifacts --output type=local,dest=./dist/tv -f docker/tv-builder.Dockerfile .
```

See [docs/architecture.md](docs/architecture.md), [docs/deployment.md](docs/deployment.md), [docs/architectural_decisions.md](docs/architectural_decisions.md), and [docs/ARCHITECTURE_ROADMAP.md](docs/ARCHITECTURE_ROADMAP.md) for deep technical details.
