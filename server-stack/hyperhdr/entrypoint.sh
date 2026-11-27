#!/usr/bin/env bash
set -euo pipefail

CONFIG_DIR="${HYPERHDR_USERDATA:-/config}"
mkdir -p "${CONFIG_DIR}"

if [ ! -f "${CONFIG_DIR}/hyperhdr.config.json" ] && [ -f /opt/hyperhdr-bootstrap/hyperhdr.config.json ]; then
    cp /opt/hyperhdr-bootstrap/hyperhdr.config.json "${CONFIG_DIR}/hyperhdr.config.json"
fi

# Apply env overrides cleanly into a temporary runtime copy if real Hue credentials are supplied,
# without mutating tracked repository files.
if [ -n "${HUE_BRIDGE_IP:-}" ] && [ "${HUE_BRIDGE_IP}" != "192.0.2.40" ] && [ -f "${CONFIG_DIR}/hyperhdr.config.json" ]; then
    python3 - <<'EOF'
import json, os
from pathlib import Path

cfg_path = Path(os.environ.get("HYPERHDR_USERDATA", "/config")) / "hyperhdr.config.json"
data = json.loads(cfg_path.read_text(encoding="utf-8"))
dev = data.setdefault("device", {})
if os.environ.get("HUE_BRIDGE_IP"):
    dev["output"] = os.environ["HUE_BRIDGE_IP"]
if os.environ.get("HUE_USERNAME") and os.environ["HUE_USERNAME"] != "YOUR_HUE_USERNAME_HERE":
    dev["username"] = os.environ["HUE_USERNAME"]
if os.environ.get("HUE_CLIENTKEY") and os.environ["HUE_CLIENTKEY"] != "YOUR_HUE_CLIENTKEY_HERE":
    dev["clientkey"] = os.environ["HUE_CLIENTKEY"]
cfg_path.write_text(json.dumps(data, indent=2), encoding="utf-8")
EOF
fi

export QT_QPA_PLATFORM=offscreen
exec hyperhdr --userdata "${CONFIG_DIR}" --service
