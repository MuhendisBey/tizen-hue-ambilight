"""Pydantic v2 domain models aligned with contracts/config-schema.json."""

from __future__ import annotations

import json
import math
from enum import Enum
from pathlib import Path
from typing import Any

from jsonschema import Draft202012Validator
from pydantic import BaseModel, ConfigDict, Field


class CaptureBackend(str, Enum):
    """Supported capture backend strategies on Samsung 65QN90B (Tizen 6.5)."""

    PPI_HW = "ppi_hw"
    VIDEO_PLANE = "video_plane"
    HYBRID_AUTO = "hybrid_auto"


class EdgeMode(str, Enum):
    """Physical LED topology presets."""

    VERTICAL_BARS = "vertical_bars"
    THREE_SIDED_GRADIENT = "three_sided_gradient"
    FULL_PERIMETER = "full_perimeter"


class EdgeDistribution(BaseModel):
    """Independent per-edge sampling point counts (0..12)."""

    model_config = ConfigDict(extra="forbid")

    left: int = Field(default=4, ge=0, le=12)
    top: int = Field(default=0, ge=0, le=12)
    right: int = Field(default=4, ge=0, le=12)
    bottom: int = Field(default=0, ge=0, le=12)

    @property
    def total_points(self) -> int:
        return self.left + self.top + self.right + self.bottom


class EdgeInsetPercent(BaseModel):
    """Margin inset percentages (1..25) to skip bezels and letterboxing."""

    model_config = ConfigDict(extra="forbid")

    horizontal: int = Field(default=10, ge=1, le=25)
    vertical: int = Field(default=8, ge=1, le=25)


class CustomPoint(BaseModel):
    """Normalized screen-space sampling descriptor for CustomPointsStrategy."""

    model_config = ConfigDict(extra="forbid")

    x: float = Field(ge=0.0, le=1.0)
    y: float = Field(ge=0.0, le=1.0)
    weight: float = Field(default=1.0, ge=0.1, le=2.0)


class SyncConfig(BaseModel):
    """Single Source of Truth configuration matching contracts/config-schema.json."""

    model_config = ConfigDict(extra="forbid")

    enabled: bool = True
    capture_backend: CaptureBackend = CaptureBackend.PPI_HW
    edge_mode: EdgeMode = EdgeMode.VERTICAL_BARS
    edge_distribution: EdgeDistribution = Field(default_factory=EdgeDistribution)
    edge_inset_percent: EdgeInsetPercent = Field(default_factory=EdgeInsetPercent)
    custom_points: list[CustomPoint] | None = None
    brightness: int = Field(default=85, ge=10, le=100)
    gamma: float = Field(default=1.45, ge=1.0, le=2.8)
    black_crush_threshold: int = Field(default=12, ge=0, le=80)
    smoothing_ms: int = Field(default=260, ge=50, le=400)
    auto_release_on_standby: bool = True

    @property
    def total_sample_points(self) -> int:
        if self.custom_points is not None:
            return len(self.custom_points)
        return self.edge_distribution.total_points

    def theoretical_ppi_fps(self, measure_delay_ms: int = 20) -> float:
        """Compute theoretical PPI hardware capture FPS for 2-slot pipelining."""
        points = self.total_sample_points
        if points <= 0:
            return 0.0
        cycles = math.ceil(points / 2)
        return round(1000.0 / (measure_delay_ms * cycles), 1)

    @property
    def odd_points_parity_hint(self) -> bool:
        """True when point count is odd and +1 point costs 0 extra hardware cycles."""
        points = self.total_sample_points
        return points > 0 and (points % 2 == 1)


class SyncConfigPatch(BaseModel):
    """Partial runtime update payload for PATCH /api/v1/config."""

    model_config = ConfigDict(extra="forbid")

    enabled: bool | None = None
    capture_backend: CaptureBackend | None = None
    edge_mode: EdgeMode | None = None
    edge_distribution: EdgeDistribution | None = None
    edge_inset_percent: EdgeInsetPercent | None = None
    custom_points: list[CustomPoint] | None = None
    brightness: int | None = Field(default=None, ge=10, le=100)
    gamma: float | None = Field(default=None, ge=1.0, le=2.8)
    black_crush_threshold: int | None = Field(default=None, ge=0, le=80)
    smoothing_ms: int | None = Field(default=None, ge=50, le=400)
    auto_release_on_standby: bool | None = None


class TvTelemetry(BaseModel):
    """Live telemetry pushed from tv-service (.tpk) over /ws/tv."""

    model_config = ConfigDict(extra="allow")

    tv_connected: bool = False
    tv_model: str = "Samsung 65QN90B"
    tv_power_state: str = "unknown"
    active_capture_backend: str = "ppi_hw"
    actual_fps: float = 0.0
    total_sample_points: int = 8
    last_rc: int = 0
    last_error: str | None = None
    hyperhdr_flatbuf_connected: bool = False
    updated_at: str | None = None


class HyperHdrStatus(BaseModel):
    """HyperHDR JSON-RPC reachability and LED device state."""

    reachable: bool = False
    led_device_enabled: bool | None = None
    last_error: str | None = None


class HomeAssistantStatus(BaseModel):
    """Home Assistant native WebSocket connection state."""

    configured: bool = False
    connected: bool = False
    last_error: str | None = None


class RuntimeStatus(BaseModel):
    """Unified status response for GET /api/v1/status and UI broadcasts."""

    config: SyncConfig
    telemetry: TvTelemetry
    hyperhdr: HyperHdrStatus
    home_assistant: HomeAssistantStatus
    effective_streaming: bool
    theoretical_ppi_fps: float
    odd_points_parity_hint: bool


def load_contract_validator(schema_path: Path) -> Draft202012Validator | None:
    """Load Draft 2020-12 JSON Schema validator if schema file exists."""
    if not schema_path.is_file():
        return None
    schema_data: dict[str, Any] = json.loads(schema_path.read_text(encoding="utf-8"))
    return Draft202012Validator(schema_data)
