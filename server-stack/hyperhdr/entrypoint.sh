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

# Idempotent v1.0.1 anti-flash migration on existing HyperHDR SQLite DB (preserves Hue pairing).
DB_PATH="${CONFIG_DIR}/db/hyperhdr.db"
if [ -f "${DB_PATH}" ]; then
    python3 - <<'EOF'
import json
import os
import sqlite3
from pathlib import Path

db_path = Path(os.environ.get("HYPERHDR_USERDATA", "/config")) / "db" / "hyperhdr.db"
conn = sqlite3.connect(str(db_path))
try:
    cur = conn.cursor()

    row = cur.execute(
        "SELECT config FROM settings WHERE type = 'smoothing' AND hyperhdr_instance = 0"
    ).fetchone()
    if row and row[0]:
        s = json.loads(row[0])
        s["type"] = "ExponentialInterpolator"
        s["updateFrequency"] = 30
        s["antiFlickeringFilter"] = False
        s["continuousOutput"] = False
        if int(s.get("time_ms", 0)) < 200:
            s["time_ms"] = 260
        cur.execute(
            "UPDATE settings SET config = ? WHERE type = 'smoothing' AND hyperhdr_instance = 0",
            (json.dumps(s),),
        )

    row = cur.execute(
        "SELECT config FROM settings WHERE type = 'color' AND hyperhdr_instance = 0"
    ).fetchone()
    if row and row[0]:
        c = json.loads(row[0])
        adj = c.get("channelAdjustment")
        if isinstance(adj, list) and adj and isinstance(adj[0], dict):
            adj[0]["gamma"] = 1.0
            adj[0]["backlightThreshold"] = 0
            adj[0]["backlightColored"] = False
            cur.execute(
                "UPDATE settings SET config = ? WHERE type = 'color' AND hyperhdr_instance = 0",
                (json.dumps(c),),
            )

    row = cur.execute(
        "SELECT config FROM settings WHERE type = 'device' AND hyperhdr_instance = 0"
    ).fetchone()
    if row and row[0]:
        d = json.loads(row[0])
        if d.get("type") == "philipshue":
            d["refreshTime"] = 33
            cur.execute(
                "UPDATE settings SET config = ? WHERE type = 'device' AND hyperhdr_instance = 0",
                (json.dumps(d),),
            )

    conn.commit()
    print("[entrypoint] Applied v1.0.1 anti-flash settings to hyperhdr.db cleanly.")
finally:
    conn.close()
EOF
fi

exec hyperhdr --userdata "${CONFIG_DIR}" --service
