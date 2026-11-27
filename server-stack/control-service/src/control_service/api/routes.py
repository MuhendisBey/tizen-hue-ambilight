"""REST (/api/v1/*) and WebSocket (/ws/tv, /ws/ui) endpoints."""

from __future__ import annotations

from fastapi import APIRouter, Request, WebSocket, WebSocketDisconnect
from pydantic import BaseModel

from control_service.hub.tv_ws_hub import TvControlHub
from control_service.models import RuntimeStatus, SyncConfig, SyncConfigPatch

router = APIRouter()


class ToggleRequest(BaseModel):
    enabled: bool | None = None


def _hub_from_request(request: Request) -> TvControlHub:
    return request.app.state.hub


def _hub_from_ws(ws: WebSocket) -> TvControlHub:
    return ws.app.state.hub


@router.get("/api/v1/config", response_model=SyncConfig)
async def get_config(request: Request) -> SyncConfig:
    return _hub_from_request(request).config


@router.put("/api/v1/config", response_model=RuntimeStatus)
async def put_config(config: SyncConfig, request: Request) -> RuntimeStatus:
    return await _hub_from_request(request).apply_config(config, source="rest_put")


@router.patch("/api/v1/config", response_model=RuntimeStatus)
async def patch_config(patch: SyncConfigPatch, request: Request) -> RuntimeStatus:
    return await _hub_from_request(request).patch_config(patch, source="rest_patch")


@router.get("/api/v1/status", response_model=RuntimeStatus)
async def get_status(request: Request) -> RuntimeStatus:
    return _hub_from_request(request).build_status()


@router.post("/api/v1/toggle", response_model=RuntimeStatus)
async def post_toggle(request: Request, body: ToggleRequest | None = None) -> RuntimeStatus:
    enabled = body.enabled if body is not None else None
    return await _hub_from_request(request).toggle(enabled=enabled)


@router.websocket("/ws/tv")
async def ws_tv(websocket: WebSocket) -> None:
    hub = _hub_from_ws(websocket)
    await hub.register_tv(websocket)
    try:
        while True:
            payload = await websocket.receive_json()
            if isinstance(payload, dict):
                await hub.handle_tv_message(payload)
    except WebSocketDisconnect:
        pass
    finally:
        await hub.unregister_tv(websocket)


@router.websocket("/ws/ui")
async def ws_ui(websocket: WebSocket) -> None:
    hub = _hub_from_ws(websocket)
    await hub.register_ui(websocket)
    try:
        while True:
            # Keep socket alive; UI updates arrive via REST PATCH or HA bridge
            await websocket.receive_text()
    except WebSocketDisconnect:
        pass
    finally:
        hub.unregister_ui(websocket)
