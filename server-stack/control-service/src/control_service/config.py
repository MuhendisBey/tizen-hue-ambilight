"""Environment configuration and atomic state.json persistence."""

from __future__ import annotations

import json
import os
import tempfile
from pathlib import Path

from jsonschema import Draft202012Validator
from pydantic import Field
from pydantic_settings import BaseSettings, SettingsConfigDict

from control_service.models import SyncConfig, load_contract_validator


def _default_schema_path() -> Path:
    env_path = os.environ.get("CONFIG_SCHEMA_PATH")
    if env_path:
        return Path(env_path)
    # src/control_service/config.py -> control-service -> server-stack -> repo root
    return Path(__file__).resolve().parents[4] / "contracts" / "config-schema.json"


class Settings(BaseSettings):
    """12-factor runtime settings loaded from environment variables."""

    model_config = SettingsConfigDict(env_file=".env", env_file_encoding="utf-8", extra="ignore")

    control_host: str = Field(default="0.0.0.0")
    control_port: int = Field(default=8765)
    state_file_path: Path = Field(default=Path("/app/data/state.json"))
    config_schema_path: Path = Field(default_factory=_default_schema_path)
    log_level: str = Field(default="INFO")

    tv_model: str = Field(default="Samsung 65QN90B")

    hyperhdr_rpc_url: str = Field(default="http://hyperhdr:8090/json-rpc")
    hyperhdr_timeout_s: float = Field(default=3.0)

    ha_ws_url: str = Field(default="")
    ha_rest_url: str = Field(default="")
    ha_access_token: str = Field(default="")
    ha_entity_prefix: str = Field(default="tizen_hue")


class StateStore:
    """Thread/async-safe atomic JSON state persistence."""

    def __init__(self, path: Path, schema_path: Path | None = None) -> None:
        self._path = path
        self._validator: Draft202012Validator | None = (
            load_contract_validator(schema_path) if schema_path else None
        )

    @property
    def path(self) -> Path:
        return self._path

    def load(self) -> SyncConfig:
        """Load persisted config or initialize defaults atomically."""
        if not self._path.is_file():
            cfg = SyncConfig()
            self.save(cfg)
            return cfg

        raw = json.loads(self._path.read_text(encoding="utf-8"))
        cfg = SyncConfig.model_validate(raw)
        if self._validator is not None:
            self._validator.validate(cfg.model_dump(mode="json"))
        return cfg

    def save(self, config: SyncConfig) -> None:
        """Validate against JSON schema (when available) and persist atomically."""
        payload = config.model_dump(mode="json")
        if self._validator is not None:
            self._validator.validate(payload)

        self._path.parent.mkdir(parents=True, exist_ok=True)
        serialized = json.dumps(payload, indent=2) + "\n"
        fd, tmp_name = tempfile.mkstemp(
            prefix=f".{self._path.name}.",
            suffix=".tmp",
            dir=str(self._path.parent),
        )
        try:
            with os.fdopen(fd, "w", encoding="utf-8") as handle:
                handle.write(serialized)
                handle.flush()
                os.fsync(handle.fileno())
            os.replace(tmp_name, self._path)
        except Exception:
            if os.path.exists(tmp_name):
                os.unlink(tmp_name)
            raise
