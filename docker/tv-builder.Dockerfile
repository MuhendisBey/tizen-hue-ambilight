# syntax=docker/dockerfile:1.7

# ==============================================================================
# Portable Multi-Stage Docker Builder for Samsung 65QN90B (Tizen 6.5) Artifacts:
#   - Stage dotnet-build: runs xUnit tests + builds tv-service .tpk (tizen60)
#   - Stage web-build:    runs Vitest + Vite ES2019 build + Chromium 85 audit + .wgt
#   - Stage hybrid-pack:  packs .tpk + .wgt into atomic TizenHueSyncHybrid.wgt via tz
#   - Stage artifacts:    exports Hybrid .wgt, .tpk, UI .wgt, and SHA256SUMS.txt
# Usage:
#   docker buildx build --target artifacts --output type=local,dest=./dist/tv -f docker/tv-builder.Dockerfile .
# ==============================================================================

FROM mcr.microsoft.com/dotnet/sdk:8.0-bookworm-slim AS dotnet-build
WORKDIR /src

ARG CONTROL_HOST=192.0.2.10

COPY tv-service ./tv-service
RUN if [ "$CONTROL_HOST" != "192.0.2.10" ]; then \
      sed -i "s/192.0.2.10/$CONTROL_HOST/g" tv-service/res/service-bootstrap.json; \
    fi && \
    dotnet test tv-service/tests/TizenHueSync.Tests.csproj -c Release --nologo && \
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

ARG VITE_CONTROL_URL=http://192.0.2.10:8765
ENV VITE_CONTROL_URL=${VITE_CONTROL_URL}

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

FROM --platform=linux/amd64 debian:bookworm-slim AS hybrid-pack
ENV TIZEN_SDK=/opt/tizen-sdk
RUN apt-get update && apt-get install -y --no-install-recommends curl ca-certificates unzip && \
    rm -rf /var/lib/apt/lists/* && \
    mkdir -p "$TIZEN_SDK" "$TIZEN_SDK-data" /tmp/pkg /out && \
    base="https://download.tizen.org/sdk/tizenstudio/official/binary" && \
    while read -r file sha; do \
      curl -fsSL -o "/tmp/$file" "$base/$file"; \
      echo "$sha  /tmp/$file" | sha256sum -c -; \
      unzip -q -o "/tmp/$file" 'data/*' -d /tmp/pkg; \
      rm -f "/tmp/$file"; \
    done <<'EOF'
tizen-core_10.0.18_ubuntu-64.zip 08b60e8f630fe0c3aafa5be9251a75d9ce173f2521375ddb803f9a3cb57f62ec
web-privilege-checker_0.0.2_ubuntu-64.zip 5dce06d92b3f046303f3baabd1e8a4bb6cfb7724e051da5d83205fd6d88f7ccc
certificate-generator_0.1.4_ubuntu-64.zip 446aa52f249205f4ad573173b02c9c38aa5de0316028b77dd189e44fd5f75964
EOF
RUN cp -R /tmp/pkg/data/. "$TIZEN_SDK/" && \
    rm -rf /tmp/pkg && \
    printf 'TIZEN_SDK_INSTALLED_PATH=%s\nTIZEN_SDK_DATA_PATH=%s\n' "$TIZEN_SDK" "$TIZEN_SDK-data" > "$TIZEN_SDK/sdk.info" && \
    chmod +x "$TIZEN_SDK"/tools/tizen-core/tz "$TIZEN_SDK"/tools/tizen-core/tgn "$TIZEN_SDK"/tools/tizen-core/ninja "$TIZEN_SDK"/tools/tizen-core/web-privilege-checker

COPY --from=dotnet-build /out/TizenHueSyncService.tpk /out/TizenHueSyncService.tpk
COPY --from=web-build /out/TizenHueSyncUI.wgt /out/TizenHueSyncUI.wgt

RUN "$TIZEN_SDK/tools/tizen-core/tz" pack \
      -t wgt \
      -k /out/TizenHueSyncService.tpk \
      -b /out/TizenHueSyncUI.wgt \
      -o /out/TizenHueSyncHybrid.wgt && \
    for f in config.xml index.html assets/app.js TizenHueSync.dll service-bootstrap.json; do \
      unzip -l /out/TizenHueSyncHybrid.wgt | grep -q "$f" || { echo "Missing $f inside TizenHueSyncHybrid.wgt" >&2; exit 1; }; \
    done

FROM debian:bookworm-slim AS checksums
WORKDIR /out
COPY --from=hybrid-pack /out/TizenHueSyncService.tpk ./TizenHueSyncService.tpk
COPY --from=hybrid-pack /out/TizenHueSyncUI.wgt ./TizenHueSyncUI.wgt
COPY --from=hybrid-pack /out/TizenHueSyncHybrid.wgt ./TizenHueSyncHybrid.wgt
RUN sha256sum TizenHueSyncHybrid.wgt TizenHueSyncService.tpk TizenHueSyncUI.wgt > SHA256SUMS.txt

FROM scratch AS artifacts
COPY --from=checksums /out/TizenHueSyncHybrid.wgt /TizenHueSyncHybrid.wgt
COPY --from=checksums /out/TizenHueSyncService.tpk /TizenHueSyncService.tpk
COPY --from=checksums /out/TizenHueSyncUI.wgt /TizenHueSyncUI.wgt
COPY --from=checksums /out/SHA256SUMS.txt /SHA256SUMS.txt
