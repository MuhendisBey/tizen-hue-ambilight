# syntax=docker/dockerfile:1.7

# ==============================================================================
# Portable Multi-Stage Docker Builder for Samsung 65QN90B (Tizen 6.5) Artifacts:
#   - Stage dotnet-build: runs xUnit tests + builds tv-service .tpk (tizen60)
#   - Stage web-build:    runs Vitest + Vite ES2019 build + Chromium 85 audit + .wgt
#   - Stage artifacts:    exports TizenHueSyncService.tpk, TizenHueSyncUI.wgt, SHA256SUMS.txt
# Usage:
#   docker buildx build --target artifacts --output type=local,dest=./dist/tv -f docker/tv-builder.Dockerfile .
# ==============================================================================

FROM mcr.microsoft.com/dotnet/sdk:8.0-bookworm-slim AS dotnet-build
WORKDIR /src

COPY tv-service ./tv-service
RUN dotnet test tv-service/tests/TizenHueSync.Tests.csproj -c Release --nologo && \
    dotnet build tv-service/TizenHueSync.csproj -c Release --nologo && \
    mkdir -p /out && \
    TPK=$(find tv-service/bin/Release -name '*.tpk' | head -n 1) && \
    test -n "$TPK" && \
    cp "$TPK" /out/TizenHueSyncService.tpk

FROM node:20-bookworm-slim AS web-build
RUN apt-get update && apt-get install -y --no-install-recommends zip python3 && \
    rm -rf /var/lib/apt/lists/*

WORKDIR /src/tv-ui
COPY tv-ui/package.json ./
RUN npm install --no-audit --no-fund
COPY tv-ui ./

RUN npm test && \
    npm run build && \
    python3 - <<'EOF'
from pathlib import Path
dist = Path("dist")
js = (dist / "assets" / "app.js").read_text(encoding="utf-8")
css = (dist / "assets" / "app.css").read_text(encoding="utf-8")
html = (dist / "index.html").read_text(encoding="utf-8")
assert "?." not in js, "Optional chaining operator leaked into Chromium 85 bundle"
assert "??" not in js, "Nullish coalescing operator leaked into Chromium 85 bundle"
assert "backdrop-filter" not in css, "GPU-heavy backdrop-filter found in Tizen 6.5 CSS"
assert 'type="module"' not in html, "ES module script tag blocked over file:// on Tizen"
print("Chromium 85 / ES2019 bundle audit PASSED.")
EOF
RUN mkdir -p /out && (cd dist && zip -qr /out/TizenHueSyncUI.wgt .)

FROM debian:bookworm-slim AS checksums
WORKDIR /out
COPY --from=dotnet-build /out/TizenHueSyncService.tpk ./TizenHueSyncService.tpk
COPY --from=web-build /out/TizenHueSyncUI.wgt ./TizenHueSyncUI.wgt
RUN sha256sum TizenHueSyncService.tpk TizenHueSyncUI.wgt > SHA256SUMS.txt

FROM scratch AS artifacts
COPY --from=checksums /out/TizenHueSyncService.tpk /TizenHueSyncService.tpk
COPY --from=checksums /out/TizenHueSyncUI.wgt /TizenHueSyncUI.wgt
COPY --from=checksums /out/SHA256SUMS.txt /SHA256SUMS.txt
