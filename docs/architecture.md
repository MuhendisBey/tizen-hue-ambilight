# System Architecture — Samsung Tizen 6.5 Hue Sync Ambilight

> **Target TV:** `Samsung 65QN90B` (Tizen 6.5, ARMv7, Chromium 85)
> **Network Notation:** All documentation diagrams use **RFC 5737** placeholder IPs (`192.0.2.x`).

---

## C4 Level 1 — System Context

```mermaid
flowchart TD
    User["TV Viewer / Homeowner"]
    HA["Home Assistant OS VM (192.0.2.30:8123)"]
    HomeKit["Apple HomeKit / Siri (via HA Template Switch)"]

    subgraph TV["Samsung 65QN90B (192.0.2.20, Tizen 6.5)"]
        TvUI["tv-ui (.wgt, Chromium 85 D-Pad App)"]
        TvSvc["tv-service (.tpk, .NET tizen60 Background Service)"]
        LocalTVApi["Samsung Local REST API (127.0.0.1:8001/api/v2/)"]
    end

    subgraph LXC["Proxmox Docker LXC (192.0.2.10)"]
        Control["control-service (FastAPI SSOT, Port 8765)"]
        HyperHDR["HyperHDR v22 (FlatBuffers 19400, JSON-RPC 8090)"]
        StateFile[("data/state.json")]
    end

    Hue["Philips Hue Bridge (192.0.2.40, DTLS UDP 2100)"]
    Lights["Hue Play Bars / Gradient Strip / Tubes"]

    User -->|"TV Remote D-Pad"| TvUI
    User -->|"Dashboard / Voice"| HomeKit
    HomeKit --> HA
    TvUI -->|"REST + WS /ws/ui"| Control
    HA <-->|"Bidirectional Native WS + REST"| Control
    Control -->|"Atomic Persist"| StateFile
    Control <-->|"WS /ws/tv (Config Push + Telemetry)"| TvSvc
    Control -->|"JSON-RPC 2.0 (8090)"| HyperHDR
    TvSvc -->|"Poll PowerState (1s)"| LocalTVApi
    TvSvc -->|"FlatBuffers RawImage (TCP 19400)"| HyperHDR
    HyperHDR -->|"HueStream DTLS 1.2 (UDP 2100)"| Hue
    Hue -->|"Zigbee Entertainment"| Lights
```

---

## C4 Level 2 — Control & Capture Pipeline Components

```mermaid
flowchart LR
    subgraph TvService["tv-service (.tpk)"]
        Power["TvPowerMonitor (1s cache, fail-open)"]
        Backend["ICaptureBackend (ppi_hw | video_plane | hybrid_auto)"]
        Strategy["ISamplingStrategy (vertical_bars | 3-sided | perimeter | custom)"]
        Color["ColorPipeline (10-bit black crush, gamma, chroma-weighted bar solver)"]
        Renderer["EdgeFrameRenderer (64x36, zero-bleed 0-edge, bilinear corners)"]
        FB["HyperHdrFlatBuffersClient (TCP 19400 mailbox + reader)"]
        WSC["WsConfigClient (/ws/tv)"]

        Power -->|"standby pauses capture"| Backend
        Backend -->|"Rgb10Sample[]"| Color
        Strategy -->|"NormalizedSamplePoint[]"| Backend
        Color -->|"EdgeFrame"| Renderer
        Renderer -->|"64x36 RGB"| FB
        WSC -->|"Hot-swap config"| Backend
        WSC -->|"Hot-swap topology"| Strategy
    end

    subgraph ControlService["control-service (FastAPI)"]
        Routes["REST /api/v1/* + WS /ws/ui & /ws/tv"]
        Hub["TvControlHub (SSOT Orchestrator)"]
        Store["StateStore (Atomic data/state.json)"]
        RPC["HyperHdrRpcClient"]
        HABridge["HomeAssistantWsBridge"]

        Routes <--> Hub
        Hub --> Store
        Hub --> RPC
        Hub <--> HABridge
    end

    WSC <-->|"WebSocket"| Routes
```

### Component Invariants

| Component | Responsibility | Non-Negotiable Invariant |
|---|---|---|
| `control-service` | Single Source of Truth (SSOT) for config and live telemetry | Neither `tv-ui` nor HA ever talks directly to HyperHDR or `tv-service`. |
| `tv-service` | Headless capture, 10-bit tone pipeline, `64x36` FlatBuffers streaming | Never reads secrets or HA tokens; receives runtime config solely via `/ws/tv`. |
| `HyperHDR` | Temporal smoothing and Philips Hue Entertainment v2 DTLS 1.2 streaming | `blackborderdetector` and `hdrToneMapping` MUST stay `false`. |
| `tv-ui` | 10-foot D-Pad settings panel + `AppControl` service watchdog | Targets ES2019 / Chromium 85 (`file://` IIFE classic script, no `backdrop-filter`). |

---

## C4 Level 3 — Capture & Sampling Strategy Class Structure

```mermaid
classDiagram
    class ICaptureBackend {
        <<interface>>
        +string Name
        +bool Initialize(out string error)
        +CaptureBatchResult Capture(IReadOnlyList~NormalizedSamplePoint~ points)
        +void Dispose()
    }
    class PpiHardwareCaptureBackend {
        -LibVideoEnhance _native
        +2-slot pipelined capture (measureDelay=20ms)
    }
    class VideoPlaneCaptureBackend {
        -LibVideoCapture _native
        -INv12ZoneSampler _sampler
        -IPqHdrToneMapper _toneMapper
        +960x540 NV12 + PQ/BT.2020 plugin
    }
    class FallbackCaptureBackend {
        -VideoPlaneCaptureBackend _primary
        -PpiHardwareCaptureBackend _fallback
        +Switches on rc=-4 (x3) or rc=-95
    }
    class CaptureBackendFactory {
        +Create(string backendName) ICaptureBackend
    }

    ICaptureBackend <|.. PpiHardwareCaptureBackend
    ICaptureBackend <|.. VideoPlaneCaptureBackend
    ICaptureBackend <|.. FallbackCaptureBackend
    FallbackCaptureBackend o-- VideoPlaneCaptureBackend
    FallbackCaptureBackend o-- PpiHardwareCaptureBackend
    CaptureBackendFactory ..> ICaptureBackend

    class ISamplingStrategy {
        <<interface>>
        +EdgeMode Mode
        +SamplePlan BuildPlan(SyncConfig config)
    }
    ISamplingStrategy <|.. VerticalBarsStrategy
    ISamplingStrategy <|.. ThreeSidedGradientStrategy
    ISamplingStrategy <|.. FullPerimeterStrategy
    ISamplingStrategy <|.. CustomPointsStrategy
```

---

## Standby Release & Hue Bridge Priority Sequence

```mermaid
sequenceDiagram
    participant TV as "Samsung 65QN90B (127.0.0.1:8001)"
    participant TPK as "tv-service (.tpk)"
    participant CS as "control-service (FastAPI)"
    participant HH as "HyperHDR (8090 / 19400)"
    participant HA as "Home Assistant (8123)"

    TPK->>TV: GET /api/v2/ (1s cached probe)
    TV-->>TPK: {"device": {"PowerState": "standby"}}
    TPK->>TPK: Halt capture loop & close TCP 19400 socket
    TPK->>CS: WS /ws/tv {"type": "power_state", "state": "standby"}
    CS->>HH: JSON-RPC {"command": "componentstate", "componentstate": {"component": "LEDDEVICE", "state": false}}
    HH-->>CS: {"success": true} (DTLS UDP 2100 released)
    CS->>HA: REST POST /api/states/sensor.tizen_hue_sync_status (power_state=standby)
```
