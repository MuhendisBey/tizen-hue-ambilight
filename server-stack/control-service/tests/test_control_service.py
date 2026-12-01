"""Deterministic unit and integration tests for control-service."""

from __future__ import annotations

import json
import os
from pathlib import Path
from typing import Any

import httpx
import pytest
from fastapi.testclient import TestClient

from control_service.adapters.ha_ws_bridge import HomeAssistantWsBridge
from control_service.adapters.hyperhdr_rpc import HyperHdrRpcClient
from control_service.config import Settings, StateStore
from control_service.main import create_app
from control_service.models import (
    CaptureBackend,
    EdgeDistribution,
    EdgeMode,
    HyperHdrStatus,
    SyncConfig,
    SyncConfigPatch,
)


class FakeHyperHdrClient:
    """In-memory spy verifying exact HyperHDR JSON-RPC state transitions."""

    def __init__(self) -> None:
        self.status = HyperHdrStatus(reachable=True, led_device_enabled=True)
        self.led_states: list[bool] = []
        self.applied: list[tuple[int, int, bool]] = []
        self.guards_ensured = False

    async def set_led_device_state(self, enabled: bool) -> bool:
        self.led_states.append(enabled)
        self.status.led_device_enabled = enabled
        return True

    async def apply_config(self, config: SyncConfig, effective_streaming: bool) -> HyperHdrStatus:
        self.led_states.append(effective_streaming)
        self.applied.append((config.brightness, config.smoothing_ms, effective_streaming))
        self.status.led_device_enabled = effective_streaming
        return self.status.model_copy()

    async def ensure_bootstrap_guards(self) -> None:
        self.guards_ensured = True

    async def probe(self) -> HyperHdrStatus:
        return self.status.model_copy()

    async def aclose(self) -> None:
        return None


def _schema_path() -> Path:
    env_path = os.environ.get("CONFIG_SCHEMA_PATH")
    if env_path and Path(env_path).is_file():
        return Path(env_path)
    for parent in Path(__file__).resolve().parents:
        candidate = parent / "contracts" / "config-schema.json"
        if candidate.is_file():
            return candidate
    raise FileNotFoundError("contracts/config-schema.json not found")


def test_state_store_atomic_roundtrip_and_schema_validation(tmp_path: Path) -> None:
    state_file = tmp_path / "data" / "state.json"
    store = StateStore(state_file, schema_path=_schema_path())

    initial = store.load()
    assert initial.enabled is True
    assert initial.capture_backend == CaptureBackend.PPI_HW
    assert initial.edge_distribution == EdgeDistribution(left=4, top=0, right=4, bottom=0)
    assert initial.smoothing_ms == 260
    assert state_file.is_file()

    updated = initial.model_copy(
        update={
            "capture_backend": CaptureBackend.HYBRID_AUTO,
            "edge_mode": EdgeMode.THREE_SIDED_GRADIENT,
            "edge_distribution": EdgeDistribution(left=2, top=6, right=2, bottom=0),
            "brightness": 72,
        }
    )
    store.save(updated)
    reloaded = store.load()
    assert reloaded == updated


def test_fps_and_odd_point_parity_hint() -> None:
    even_cfg = SyncConfig(edge_distribution=EdgeDistribution(left=3, top=0, right=3, bottom=0))
    assert even_cfg.total_sample_points == 6
    assert even_cfg.theoretical_ppi_fps(20) == 16.7
    assert even_cfg.odd_points_parity_hint is False

    odd_cfg = SyncConfig(edge_distribution=EdgeDistribution(left=3, top=1, right=3, bottom=0))
    assert odd_cfg.total_sample_points == 7
    assert odd_cfg.theoretical_ppi_fps(20) == 12.5
    assert odd_cfg.odd_points_parity_hint is True


@pytest.mark.asyncio
async def test_hyperhdr_rpc_payloads_conform_to_v22_schema() -> None:
    sent_payloads: list[dict[str, Any]] = []

    def handler(request: httpx.Request) -> httpx.Response:
        sent_payloads.append(json.loads(request.content.decode("utf-8")))
        return httpx.Response(200, json={"success": True})

    async with httpx.AsyncClient(transport=httpx.MockTransport(handler)) as http:
        rpc = HyperHdrRpcClient("http://hyperhdr:8090/json-rpc", client=http)
        await rpc.ensure_bootstrap_guards()
        await rpc.apply_config(SyncConfig(brightness=75, smoothing_ms=220), effective_streaming=True)

    assert sent_payloads == [
        {"command": "componentstate", "componentstate": {"component": "BLACKBORDER", "state": False}},
        {"command": "componentstate", "componentstate": {"component": "HDR", "state": False}},
        {"command": "componentstate", "componentstate": {"component": "LEDDEVICE", "state": True}},
        {"command": "adjustment", "adjustment": {"scaleOutput": 0.75}},
        {"command": "smoothing", "subcommand": "all", "time": 220},
    ]


def test_rest_and_ws_tv_standby_auto_release(tmp_path: Path) -> None:
    settings = Settings(
        state_file_path=tmp_path / "state.json",
        config_schema_path=_schema_path(),
        ha_ws_url="",
        ha_access_token="",
    )
    fake_hh = FakeHyperHdrClient()
    app = create_app(settings=settings, hyperhdr_client=fake_hh)  # type: ignore[arg-type]

    with TestClient(app) as client:
        assert fake_hh.guards_ensured is True

        r = client.get("/api/v1/status")
        assert r.status_code == 200
        assert r.json()["effective_streaming"] is True

        # Connect UI and TV WebSockets simultaneously
        with client.websocket_connect("/ws/ui") as ui_ws, client.websocket_connect("/ws/tv") as tv_ws:
            ui_initial = ui_ws.receive_json()
            assert ui_initial["type"] == "status"

            tv_cfg = tv_ws.receive_json()
            assert tv_cfg["type"] == "config"
            assert tv_cfg["config"]["capture_backend"] == "ppi_hw"

            # Drain tv connect status broadcast on UI
            ui_connected_msg = ui_ws.receive_json()
            assert ui_connected_msg["status"]["telemetry"]["tv_connected"] is True

            # PATCH from UI propagates to TV WS + persists + pushes to HyperHDR
            patch_resp = client.patch(
                "/api/v1/config",
                json={
                    "edge_mode": "three_sided_gradient",
                    "edge_distribution": {"left": 2, "top": 6, "right": 2, "bottom": 0},
                    "brightness": 90,
                },
            )
            assert patch_resp.status_code == 200
            pushed_tv = tv_ws.receive_json()
            assert pushed_tv["type"] == "config"
            assert pushed_tv["config"]["edge_distribution"]["top"] == 6
            assert fake_hh.applied[-1] == (90, 260, True)

            # Drain UI broadcast from patch
            ui_ws.receive_json()

            # Nested telemetry payload from tv-service updates actual_fps & flatbuf state
            tv_ws.send_json(
                {
                    "type": "telemetry",
                    "payload": {
                        "actual_fps": 12.4,
                        "hyperhdr_flatbuf_connected": True,
                    },
                }
            )
            tele_msg = ui_ws.receive_json()
            assert tele_msg["status"]["telemetry"]["actual_fps"] == 12.4
            assert tele_msg["status"]["telemetry"]["hyperhdr_flatbuf_connected"] is True

            # TV sends standby event -> HyperHDR LEDDEVICE disabled automatically
            tv_ws.send_json({"type": "power_state", "state": "standby"})
            standby_msg = ui_ws.receive_json()
            assert standby_msg["status"]["telemetry"]["tv_power_state"] == "standby"
            assert standby_msg["status"]["effective_streaming"] is False
            assert fake_hh.led_states[-1] is False

            # TV wakes from standby -> full config (brightness + smoothing) re-pushed to HyperHDR
            applied_before_wake = len(fake_hh.applied)
            tv_ws.send_json({"type": "power_state", "state": "on"})
            wake_msg = ui_ws.receive_json()
            assert wake_msg["status"]["telemetry"]["tv_power_state"] == "on"
            assert wake_msg["status"]["effective_streaming"] is True
            assert len(fake_hh.applied) == applied_before_wake + 1
            assert fake_hh.applied[-1] == (90, 260, True)

            # Toggle off/on via REST
            toggle_resp = client.post("/api/v1/toggle", json={"enabled": False})
            assert toggle_resp.status_code == 200
            assert toggle_resp.json()["config"]["enabled"] is False


def test_ha_bridge_parses_helper_events() -> None:
    async def noop(_patch: SyncConfigPatch) -> None:
        return None

    bridge = HomeAssistantWsBridge(
        ws_url="ws://192.0.2.30:8123/api/websocket",
        rest_url="http://192.0.2.30:8123/api",
        access_token="YOUR_HA_ACCESS_TOKEN_HERE",
        entity_prefix="tizen_hue",
        on_remote_patch=noop,
    )
    assert bridge.status.configured is False
    assert bridge.parse_entity_state_to_patch("input_boolean.tizen_hue_sync", "off") == SyncConfigPatch(
        enabled=False
    )
    assert bridge.parse_entity_state_to_patch(
        "input_select.tizen_hue_capture_backend", "hybrid_auto"
    ) == SyncConfigPatch(capture_backend=CaptureBackend.HYBRID_AUTO)
    assert bridge.parse_entity_state_to_patch("input_number.tizen_hue_gamma", "2.1") == SyncConfigPatch(
        gamma=2.1
    )
