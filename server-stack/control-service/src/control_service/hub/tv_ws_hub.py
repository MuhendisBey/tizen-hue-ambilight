"""Central SSOT orchestrator managing TV .tpk and UI .wgt WebSocket connections."""

from __future__ import annotations

import asyncio
import logging
from datetime import datetime, timezone
from typing import Any

from fastapi import WebSocket

from control_service.adapters.ha_ws_bridge import HomeAssistantWsBridge
from control_service.adapters.hyperhdr_rpc import IHyperHdrClient
from control_service.config import StateStore
from control_service.models import (
    RuntimeStatus,
    SyncConfig,
    SyncConfigPatch,
    TvTelemetry,
)

logger = logging.getLogger(__name__)


class TvControlHub:
    """Coordinates runtime config, TV telemetry, HyperHDR LEDDEVICE, and UI/HA sync."""

    def __init__(
        self,
        store: StateStore,
        hyperhdr: IHyperHdrClient,
        tv_model: str = "Samsung 65QN90B",
        ha_bridge: HomeAssistantWsBridge | None = None,
    ) -> None:
        self._store = store
        self._hyperhdr = hyperhdr
        self._ha_bridge = ha_bridge
        self._config = store.load()
        self._telemetry = TvTelemetry(
            tv_model=tv_model,
            total_sample_points=self._config.total_sample_points,
        )
        self._lock = asyncio.Lock()
        self._tv_clients: set[WebSocket] = set()
        self._ui_clients: set[WebSocket] = set()

    def attach_ha_bridge(self, ha_bridge: HomeAssistantWsBridge) -> None:
        self._ha_bridge = ha_bridge

    @property
    def config(self) -> SyncConfig:
        return self._config

    @property
    def effective_streaming(self) -> bool:
        if not self._config.enabled:
            return False
        if self._config.auto_release_on_standby and self._telemetry.tv_power_state == "standby":
            return False
        return True

    def build_status(self) -> RuntimeStatus:
        ha_status = (
            self._ha_bridge.status
            if self._ha_bridge is not None
            else {"configured": False, "connected": False, "last_error": None}
        )
        return RuntimeStatus(
            config=self._config,
            telemetry=self._telemetry,
            hyperhdr=self._hyperhdr.status,  # type: ignore[attr-defined]
            home_assistant=ha_status,  # type: ignore[arg-type]
            effective_streaming=self.effective_streaming,
            theoretical_ppi_fps=self._config.theoretical_ppi_fps(),
            odd_points_parity_hint=self._config.odd_points_parity_hint,
        )

    async def startup_sync(self) -> None:
        """Apply persisted state to HyperHDR on boot without crashing if HyperHDR is warming up."""
        await self._hyperhdr.ensure_bootstrap_guards()
        await self._hyperhdr.apply_config(self._config, self.effective_streaming)

    async def apply_config(self, next_config: SyncConfig, source: str = "api") -> RuntimeStatus:
        """Persist validated config, push to HyperHDR, broadcast to TV & UIs, and sync HA."""
        async with self._lock:
            self._store.save(next_config)
            self._config = next_config
            self._telemetry.total_sample_points = next_config.total_sample_points
            await self._hyperhdr.apply_config(next_config, self.effective_streaming)
            status = self.build_status()

        await self._broadcast_tv({"type": "config", "config": next_config.model_dump(mode="json")})
        await self._broadcast_ui({"type": "status", "status": status.model_dump(mode="json")})
        if self._ha_bridge is not None and source != "home_assistant":
            await self._ha_bridge.publish_runtime_status(status)
        return status

    async def patch_config(self, patch: SyncConfigPatch, source: str = "api") -> RuntimeStatus:
        """Merge non-null fields from patch into current config and apply atomically."""
        updates = patch.model_dump(exclude_unset=True, exclude_none=True)
        merged_dict = self._config.model_dump(mode="python")
        # Allow explicit nulling of custom_points when sent in JSON body
        if "custom_points" in patch.model_fields_set and patch.custom_points is None:
            merged_dict["custom_points"] = None
        merged_dict.update(updates)
        next_config = SyncConfig.model_validate(merged_dict)
        return await self.apply_config(next_config, source=source)

    async def toggle(self, enabled: bool | None = None) -> RuntimeStatus:
        target = (not self._config.enabled) if enabled is None else enabled
        return await self.patch_config(SyncConfigPatch(enabled=target), source="toggle")

    async def register_tv(self, ws: WebSocket) -> None:
        await ws.accept()
        self._tv_clients.add(ws)
        self._telemetry.tv_connected = True
        self._telemetry.updated_at = datetime.now(timezone.utc).isoformat()
        await ws.send_json({"type": "config", "config": self._config.model_dump(mode="json")})
        await self._broadcast_status()

    async def unregister_tv(self, ws: WebSocket) -> None:
        self._tv_clients.discard(ws)
        self._telemetry.tv_connected = len(self._tv_clients) > 0
        self._telemetry.updated_at = datetime.now(timezone.utc).isoformat()
        await self._broadcast_status()

    async def handle_tv_message(self, payload: dict[str, Any]) -> None:
        """Process telemetry or power_state notifications from tv-service (.tpk)."""
        msg_type = payload.get("type")
        prev_streaming = self.effective_streaming

        if msg_type == "power_state":
            state = str(payload.get("state", "unknown")).lower()
            self._telemetry.tv_power_state = state
            self._telemetry.tv_connected = True
            self._telemetry.updated_at = datetime.now(timezone.utc).isoformat()
            logger.info("TV power state updated -> %s", state)
        elif msg_type == "telemetry":
            telem = payload.get("payload") if isinstance(payload.get("payload"), dict) else payload
            for field in (
                "tv_model",
                "tv_power_state",
                "active_capture_backend",
                "actual_fps",
                "total_sample_points",
                "last_rc",
                "last_error",
                "hyperhdr_flatbuf_connected",
            ):
                if field in telem:
                    setattr(self._telemetry, field, telem[field])
            self._telemetry.tv_connected = True
            self._telemetry.updated_at = datetime.now(timezone.utc).isoformat()
        else:
            return

        next_streaming = self.effective_streaming
        if next_streaming != prev_streaming:
            logger.info(
                "Effective streaming changed (%s -> %s); syncing HyperHDR config & LEDDEVICE",
                prev_streaming,
                next_streaming,
            )
            await self._hyperhdr.apply_config(self._config, next_streaming)

        status = self.build_status()
        await self._broadcast_ui({"type": "status", "status": status.model_dump(mode="json")})
        if self._ha_bridge is not None and (msg_type == "power_state" or next_streaming != prev_streaming):
            await self._ha_bridge.publish_runtime_status(status)

    async def register_ui(self, ws: WebSocket) -> None:
        await ws.accept()
        self._ui_clients.add(ws)
        await ws.send_json({"type": "status", "status": self.build_status().model_dump(mode="json")})

    def unregister_ui(self, ws: WebSocket) -> None:
        self._ui_clients.discard(ws)

    async def _broadcast_status(self) -> None:
        status = self.build_status()
        await self._broadcast_ui({"type": "status", "status": status.model_dump(mode="json")})

    async def _broadcast_tv(self, msg: dict[str, Any]) -> None:
        dead: list[WebSocket] = []
        for ws in list(self._tv_clients):
            try:
                await ws.send_json(msg)
            except Exception:
                dead.append(ws)
        for ws in dead:
            self._tv_clients.discard(ws)

    async def _broadcast_ui(self, msg: dict[str, Any]) -> None:
        dead: list[WebSocket] = []
        for ws in list(self._ui_clients):
            try:
                await ws.send_json(msg)
            except Exception:
                dead.append(ws)
        for ws in dead:
            self._ui_clients.discard(ws)
