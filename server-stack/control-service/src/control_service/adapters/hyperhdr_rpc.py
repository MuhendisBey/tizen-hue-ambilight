"""Async HyperHDR JSON-RPC 2.0 adapter conforming to HyperHDR v20-v22 schemas."""

from __future__ import annotations

import logging
from typing import Any, Protocol

import httpx

from control_service.models import HyperHdrStatus, SyncConfig

logger = logging.getLogger(__name__)


class IHyperHdrClient(Protocol):
    """Dependency-inverted interface for HyperHDR control operations."""

    async def set_led_device_state(self, enabled: bool) -> bool: ...
    async def apply_config(self, config: SyncConfig, effective_streaming: bool) -> HyperHdrStatus: ...
    async def ensure_bootstrap_guards(self) -> None: ...
    async def probe(self) -> HyperHdrStatus: ...
    async def aclose(self) -> None: ...


class HyperHdrRpcClient:
    """Communicates with HyperHDR HTTP JSON-RPC endpoint (default port 8090)."""

    def __init__(
        self,
        rpc_url: str,
        timeout_s: float = 3.0,
        client: httpx.AsyncClient | None = None,
    ) -> None:
        self._rpc_url = rpc_url
        self._owns_client = client is None
        self._client = client or httpx.AsyncClient(timeout=timeout_s)
        self._status = HyperHdrStatus()

    @property
    def status(self) -> HyperHdrStatus:
        return self._status

    async def aclose(self) -> None:
        if self._owns_client:
            await self._client.aclose()

    async def _call(self, payload: dict[str, Any]) -> dict[str, Any] | None:
        try:
            resp = await self._client.post(self._rpc_url, json=payload)
            resp.raise_for_status()
            data = resp.json()
            if isinstance(data, dict) and data.get("success", True):
                self._status.reachable = True
                self._status.last_error = None
                return data
            err = data.get("error", "Unknown HyperHDR RPC error") if isinstance(data, dict) else "Invalid reply"
            self._status.reachable = True
            self._status.last_error = str(err)
            logger.warning("HyperHDR RPC rejected command %s: %s", payload.get("command"), err)
            return None
        except Exception as exc:
            self._status.reachable = False
            self._status.last_error = str(exc)
            logger.debug("HyperHDR RPC call failed (%s): %s", payload.get("command"), exc)
            return None

    async def set_led_device_state(self, enabled: bool) -> bool:
        """Enable/disable LEDDEVICE so Hue Entertainment DTLS UDP 2100 is released cleanly."""
        res = await self._call(
            {
                "command": "componentstate",
                "componentstate": {"component": "LEDDEVICE", "state": enabled},
            }
        )
        if res is not None:
            self._status.led_device_enabled = enabled
            return True
        return False

    async def set_brightness(self, brightness_pct: int) -> bool:
        """Push brightness via HyperHDR v20+ adjustment.scaleOutput (0.10..1.00)."""
        scale = round(max(10, min(100, brightness_pct)) / 100.0, 2)
        res = await self._call(
            {
                "command": "adjustment",
                "adjustment": {"scaleOutput": scale},
            }
        )
        return res is not None

    async def set_smoothing(self, smoothing_ms: int) -> bool:
        """Push temporal smoothing window (ms) via HyperHDR smoothing.all."""
        clamped = max(50, min(400, smoothing_ms))
        res = await self._call(
            {
                "command": "smoothing",
                "subcommand": "all",
                "time": clamped,
            }
        )
        return res is not None

    async def ensure_bootstrap_guards(self) -> None:
        """Disable Black Border Detection and HDR Tone Mapping inside HyperHDR."""
        for component in ("BLACKBORDER", "HDR"):
            await self._call(
                {
                    "command": "componentstate",
                    "componentstate": {"component": component, "state": False},
                }
            )

    async def apply_config(self, config: SyncConfig, effective_streaming: bool) -> HyperHdrStatus:
        """Push LEDDEVICE state, brightness, and smoothing to HyperHDR."""
        await self.set_led_device_state(effective_streaming)
        if effective_streaming:
            await self.set_brightness(config.brightness)
            await self.set_smoothing(config.smoothing_ms)
        return self._status.model_copy()

    async def probe(self) -> HyperHdrStatus:
        """Query serverinfo to verify HyperHDR availability and LEDDEVICE state."""
        res = await self._call({"command": "serverinfo"})
        if res and isinstance(res.get("info"), dict):
            components = res["info"].get("components", [])
            for comp in components:
                if isinstance(comp, dict) and comp.get("name") == "LEDDEVICE":
                    self._status.led_device_enabled = bool(comp.get("enabled"))
                    break
        return self._status.model_copy()
