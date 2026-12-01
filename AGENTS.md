# AGENTS.md — `tizen-hue-ambilight` (Public Monorepo)

**Current Milestone:** `v1.0.1` (Anti-flash stabilization: luminance-decoupled chroma solver, asymmetric `EdgeTemporalFilter`, HyperHDR `ExponentialInterpolator`, standby wake sync, and nested telemetry fix verified live)

## 1. Non-Negotiable Engineering Guardrails
- **Zero Secrets / Zero RFC1918 LAN IPs:** Never commit `.env`, `settings.yaml`, `secrets.env*`, `*.p12`, `profiles.xml`, `192.168.x.x`, `10.x.x.x`, `172.16-31.x.x`, or real tokens/age keys. Always use RFC 5737 placeholders (`192.0.2.x`).
- **Tizen 6.5 Target (`Samsung 65QN90B`):**
  - Package Layout: Hybrid `.wgt` (`TizenAmbiU` package with `TizenAmbiU.SettingsUI` launcher and `TizenAmbiU.TizenHueSync` background service) packed via `tz pack` or standalone `.tpk`/`.wgt`.
  - Zero out-of-band runtime dependencies: CoreCLR on Tizen 6.5 lacks `System.Text.Json` in shared framework; `MiniJson` provides zero-dependency JSON serialization.
  - `tv-service/TizenHueSync.csproj` MUST target `<TargetFramework>tizen60</TargetFramework>` (`Tizen.NET.Sdk/1.1.9`) — `net6.0-tizen*` fails to start on Tizen 6.5.
  - `Program.Main()` MUST set `GCSettings.LatencyMode = GCLatencyMode.Batch` because Tizen `dotnet-launcher` ignores `.runtimeconfig.json`.
  - `tv-ui/vite.config.ts` MUST target `es2019` + `chrome85` + `format: 'iife'` with `<script defer>` (Tizen `file://` blocks ES modules) and ZERO `backdrop-filter`.
- **HyperHDR v22 Invariants:** Keep `blackborderdetector.enable: false` and `hdrToneMapping.enable: false`. JSON-RPC `adjustment` uses `scaleOutput` (`0.10..1.00`), and `smoothing` requires `"subcommand": "all"`.
- **Double-Layered Exclusions:** `.gitignore` and `.dockerignore` must stay synchronized.

## 2. State Contract (`contracts/config-schema.json`)
| Field | Type / Range | Default | Notes |
|---|---|---|---|
| `enabled` | `bool` | `true` | Releases HyperHDR `LEDDEVICE` when `false` |
| `capture_backend` | `ppi_hw \| video_plane \| hybrid_auto` | `ppi_hw` | Hot-swappable via `CaptureBackendFactory` |
| `edge_mode` | `vertical_bars \| three_sided_gradient \| full_perimeter` | `vertical_bars` | Strategy-driven edge layout |
| `edge_distribution` | `{left, top, right, bottom}` (`0..12`) | `4-0-4-0` | Supports asymmetric arrays (`2-6-2-0`) |
| `edge_inset_percent` | `{horizontal, vertical}` (`1..25`) | `10 / 8` | Bezel/letterbox margin inset |
| `custom_points` | `[{x,y,weight}] \| null` | `null` | v2.0 GUI calibration override (`CustomPointsStrategy`) |
| `brightness` | `int` (`10..100`) | `85` | Mapped to HyperHDR `scaleOutput` |
| `gamma` | `float` (`1.0..2.8`) | `1.45` | Direct gamma applied in `tv-service` 10-bit pipeline |
| `black_crush_threshold` | `int` (`0..80`) | `12` | Snaps dark-scene noise to `(0,0,0)` |
| `smoothing_ms` | `int` (`50..400`) | `260` | Pushed to HyperHDR `smoothing.all` & `EdgeTemporalFilter` |
| `auto_release_on_standby` | `bool` | `true` | Driven by `TvPowerMonitor` (`127.0.0.1:8001/api/v2/`) |

## 3. Module Map
- `contracts/config-schema.json` — Shared JSON Schema (SSOT)
- `server-stack/` — `docker-compose.yml`, `hyperhdr/`, `control-service/` (`src/control_service/`, `tests/`)
- `tv-service/` — `TizenHueSync.csproj`, `tizen-manifest.xml`, `src/{Config,Capture,Output}/`, `tests/`
- `tv-ui/` — `config.xml`, `vite.config.ts`, `src/{api,input,app.ts,styles.css}`, `tests/`
- `docker/tv-builder.Dockerfile` — Portable BuildKit builder for `.tpk` + `.wgt`
- `ha-package/tizen_hue_sync.yaml` — Home Assistant helpers + Apple HomeKit template switch
- `docs/` — `architecture.md`, `deployment.md`, `architectural_decisions.md`, `ARCHITECTURE_ROADMAP.md`

## 4. Verification Commands
```bash
docker buildx build --target test -f server-stack/control-service/Dockerfile .
docker buildx build --target artifacts --output type=local,dest=./dist/tv -f docker/tv-builder.Dockerfile .
```
