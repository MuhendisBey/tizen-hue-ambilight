"""Bidirectional Home Assistant Native WebSocket + REST state bridge."""

from __future__ import annotations

import asyncio
import json
import logging
import time
from collections.abc import Awaitable, Callable
from typing import Any

import httpx
import websockets

from control_service.models import (
    CaptureBackend,
    EdgeMode,
    HomeAssistantStatus,
    RuntimeStatus,
    SyncConfigPatch,
)

logger = logging.getLogger(__name__)

_TOKEN_PLACEHOLDERS = {"", "YOUR_HA_ACCESS_TOKEN_HERE"}


class HomeAssistantWsBridge:
    """Connects to Home Assistant /api/websocket with echo suppression and auto-reconnect."""

    def __init__(
        self,
        ws_url: str,
        rest_url: str,
        access_token: str,
        entity_prefix: str,
        on_remote_patch: Callable[[SyncConfigPatch], Awaitable[None]],
        http_client: httpx.AsyncClient | None = None,
    ) -> None:
        self._ws_url = ws_url.strip()
        self._rest_url = rest_url.strip().rstrip("/")
        self._token = access_token.strip()
        self._prefix = entity_prefix.strip() or "tizen_hue"
        self._on_remote_patch = on_remote_patch
        self._owns_http = http_client is None
        self._http = http_client or httpx.AsyncClient(timeout=4.0)

        self._configured = bool(self._ws_url and self._token not in _TOKEN_PLACEHOLDERS)
        self._status = HomeAssistantStatus(configured=self._configured, connected=False)
        self._ws: Any = None
        self._msg_id = 1
        self._task: asyncio.Task[None] | None = None
        self._stop_event = asyncio.Event()
        # Echo suppression window per entity_id (monotonic deadline)
        self._echo_guard: dict[str, float] = {}

        self._entity_map = {
            "enabled": f"input_boolean.{self._prefix}_sync",
            "capture_backend": f"input_select.{self._prefix}_capture_backend",
            "edge_mode": f"input_select.{self._prefix}_edge_mode",
            "brightness": f"input_number.{self._prefix}_brightness",
            "gamma": f"input_number.{self._prefix}_gamma",
            "black_crush_threshold": f"input_number.{self._prefix}_black_crush",
            "smoothing_ms": f"input_number.{self._prefix}_smoothing",
        }
        self._reverse_map = {v: k for k, v in self._entity_map.items()}

    @property
    def status(self) -> HomeAssistantStatus:
        return self._status.model_copy()

    def start(self) -> None:
        if not self._configured:
            logger.info("Home Assistant bridge disabled (no real HA_ACCESS_TOKEN configured)")
            return
        if self._task is None or self._task.done():
            self._stop_event.clear()
            self._task = asyncio.create_task(self._run_loop(), name="ha-ws-bridge")

    async def stop(self) -> None:
        self._stop_event.set()
        if self._task is not None:
            self._task.cancel()
            try:
                await self._task
            except asyncio.CancelledError:
                pass
            self._task = None
        if self._ws is not None:
            try:
                await self._ws.close()
            except Exception:
                pass
            self._ws = None
        if self._owns_http:
            await self._http.aclose()

    def _next_id(self) -> int:
        val = self._msg_id
        self._msg_id += 1
        return val

    async def _run_loop(self) -> None:
        backoff = 1.0
        while not self._stop_event.is_set():
            try:
                async with websockets.connect(self._ws_url, ping_interval=20, ping_timeout=10) as ws:
                    self._ws = ws
                    await self._authenticate_and_subscribe(ws)
                    self._status.connected = True
                    self._status.last_error = None
                    backoff = 1.0

                    async for raw in ws:
                        if self._stop_event.is_set():
                            break
                        await self._handle_message(json.loads(raw))
            except asyncio.CancelledError:
                raise
            except Exception as exc:
                self._status.connected = False
                self._status.last_error = str(exc)
                logger.warning("HA WebSocket disconnected (%s); retrying in %.1fs", exc, backoff)
            finally:
                self._ws = None
                self._status.connected = False

            try:
                await asyncio.wait_for(self._stop_event.wait(), timeout=backoff)
            except TimeoutError:
                pass
            backoff = min(backoff * 2.0, 30.0)

    async def _authenticate_and_subscribe(self, ws: Any) -> None:
        hello = json.loads(await ws.recv())
        if hello.get("type") != "auth_required":
            raise RuntimeError(f"Unexpected HA greeting: {hello}")

        await ws.send(json.dumps({"type": "auth", "access_token": self._token}))
        auth_reply = json.loads(await ws.recv())
        if auth_reply.get("type") != "auth_ok":
            raise RuntimeError(f"HA auth failed: {auth_reply}")

        await ws.send(
            json.dumps(
                {
                    "id": self._next_id(),
                    "type": "subscribe_events",
                    "event_type": "state_changed",
                }
            )
        )

    async def _handle_message(self, msg: dict[str, Any]) -> None:
        if msg.get("type") != "event":
            return
        event = msg.get("event", {})
        if event.get("event_type") != "state_changed":
            return
        data = event.get("data", {})
        entity_id = data.get("entity_id")
        if entity_id not in self._reverse_map:
            return

        now = time.monotonic()
        if self._echo_guard.get(entity_id, 0.0) > now:
            return

        new_state = (data.get("new_state") or {}).get("state")
        if new_state in (None, "unknown", "unavailable"):
            return

        patch = self.parse_entity_state_to_patch(entity_id, str(new_state))
        if patch is not None:
            await self._on_remote_patch(patch)

    def parse_entity_state_to_patch(self, entity_id: str, state: str) -> SyncConfigPatch | None:
        """Convert a Home Assistant helper state_changed event into a SyncConfigPatch."""
        field = self._reverse_map.get(entity_id)
        if field is None:
            return None

        try:
            if field == "enabled":
                return SyncConfigPatch(enabled=(state.lower() == "on"))
            if field == "capture_backend":
                return SyncConfigPatch(capture_backend=CaptureBackend(state))
            if field == "edge_mode":
                return SyncConfigPatch(edge_mode=EdgeMode(state))
            if field == "brightness":
                return SyncConfigPatch(brightness=int(round(float(state))))
            if field == "gamma":
                return SyncConfigPatch(gamma=round(float(state), 2))
            if field == "black_crush_threshold":
                return SyncConfigPatch(black_crush_threshold=int(round(float(state))))
            if field == "smoothing_ms":
                return SyncConfigPatch(smoothing_ms=int(round(float(state))))
        except Exception as exc:
            logger.warning("Ignoring invalid HA state for %s=%r: %s", entity_id, state, exc)
        return None

    async def publish_runtime_status(self, runtime: RuntimeStatus) -> None:
        """Push SSOT config to HA helper entities and telemetry to sensor.tizen_hue_sync_status."""
        if not self._configured:
            return

        cfg = runtime.config
        if self._ws is not None and self._status.connected:
            calls: list[tuple[str, str, dict[str, Any]]] = [
                (
                    self._entity_map["enabled"],
                    "input_boolean",
                    {"service": "turn_on" if cfg.enabled else "turn_off"},
                ),
                (
                    self._entity_map["capture_backend"],
                    "input_select",
                    {"service": "select_option", "data": {"option": cfg.capture_backend.value}},
                ),
                (
                    self._entity_map["edge_mode"],
                    "input_select",
                    {"service": "select_option", "data": {"option": cfg.edge_mode.value}},
                ),
                (
                    self._entity_map["brightness"],
                    "input_number",
                    {"service": "set_value", "data": {"value": cfg.brightness}},
                ),
                (
                    self._entity_map["gamma"],
                    "input_number",
                    {"service": "set_value", "data": {"value": cfg.gamma}},
                ),
                (
                    self._entity_map["black_crush_threshold"],
                    "input_number",
                    {"service": "set_value", "data": {"value": cfg.black_crush_threshold}},
                ),
                (
                    self._entity_map["smoothing_ms"],
                    "input_number",
                    {"service": "set_value", "data": {"value": cfg.smoothing_ms}},
                ),
            ]
            now = time.monotonic()
            for entity_id, domain, spec in calls:
                self._echo_guard[entity_id] = now + 2.0
                payload: dict[str, Any] = {
                    "id": self._next_id(),
                    "type": "call_service",
                    "domain": domain,
                    "service": spec["service"],
                    "target": {"entity_id": entity_id},
                }
                if "data" in spec:
                    payload["service_data"] = spec["data"]
                try:
                    await self._ws.send(json.dumps(payload))
                except Exception as exc:
                    logger.debug("Failed HA call_service for %s: %s", entity_id, exc)

        if self._rest_url:
            sensor_state = (
                "streaming"
                if runtime.effective_streaming
                else ("standby" if runtime.telemetry.tv_power_state == "standby" else "paused")
            )
            body = {
                "state": sensor_state,
                "attributes": {
                    "friendly_name": "Tizen Hue Sync Status",
                    "tv_model": runtime.telemetry.tv_model,
                    "tv_connected": runtime.telemetry.tv_connected,
                    "tv_power_state": runtime.telemetry.tv_power_state,
                    "active_capture_backend": runtime.telemetry.active_capture_backend,
                    "actual_fps": runtime.telemetry.actual_fps,
                    "total_sample_points": cfg.total_sample_points,
                    "edge_distribution": cfg.edge_distribution.model_dump(mode="json"),
                    "edge_mode": cfg.edge_mode.value,
                    "hyperhdr_reachable": runtime.hyperhdr.reachable,
                },
            }
            try:
                await self._http.post(
                    f"{self._rest_url}/states/sensor.{self._prefix}_sync_status",
                    headers={"Authorization": f"Bearer {self._token}"},
                    json=body,
                )
            except Exception as exc:
                logger.debug("Failed HA REST sensor update: %s", exc)
