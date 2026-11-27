"""FastAPI application entrypoint with lifespan orchestration."""

from __future__ import annotations

import logging
from collections.abc import AsyncIterator
from contextlib import asynccontextmanager

from fastapi import FastAPI
from fastapi.middleware.cors import CORSMiddleware

from control_service.adapters.ha_ws_bridge import HomeAssistantWsBridge
from control_service.adapters.hyperhdr_rpc import HyperHdrRpcClient
from control_service.api.routes import router
from control_service.config import Settings, StateStore
from control_service.hub.tv_ws_hub import TvControlHub
from control_service.models import SyncConfigPatch


def create_app(
    settings: Settings | None = None,
    hyperhdr_client: HyperHdrRpcClient | None = None,
) -> FastAPI:
    cfg = settings or Settings()
    logging.basicConfig(
        level=getattr(logging, cfg.log_level.upper(), logging.INFO),
        format="%(asctime)s %(levelname)s [%(name)s] %(message)s",
    )

    store = StateStore(cfg.state_file_path, schema_path=cfg.config_schema_path)
    hyperhdr = hyperhdr_client or HyperHdrRpcClient(
        rpc_url=cfg.hyperhdr_rpc_url,
        timeout_s=cfg.hyperhdr_timeout_s,
    )
    hub = TvControlHub(store=store, hyperhdr=hyperhdr, tv_model=cfg.tv_model)

    async def on_ha_patch(patch: SyncConfigPatch) -> None:
        await hub.patch_config(patch, source="home_assistant")

    ha_bridge = HomeAssistantWsBridge(
        ws_url=cfg.ha_ws_url,
        rest_url=cfg.ha_rest_url,
        access_token=cfg.ha_access_token,
        entity_prefix=cfg.ha_entity_prefix,
        on_remote_patch=on_ha_patch,
    )
    hub.attach_ha_bridge(ha_bridge)

    @asynccontextmanager
    async def lifespan(_app: FastAPI) -> AsyncIterator[None]:
        await hub.startup_sync()
        ha_bridge.start()
        try:
            yield
        finally:
            await ha_bridge.stop()
            await hyperhdr.aclose()

    app = FastAPI(
        title="Tizen Hue Sync Control Service",
        version="0.1.0",
        lifespan=lifespan,
    )
    app.add_middleware(
        CORSMiddleware,
        allow_origins=["*"],
        allow_credentials=False,
        allow_methods=["*"],
        allow_headers=["*"],
    )
    app.state.settings = cfg
    app.state.hub = hub
    app.include_router(router)
    return app


app = create_app()
