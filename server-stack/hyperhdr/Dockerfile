# syntax=docker/dockerfile:1.7

FROM debian:bookworm-slim AS downloader
ARG HYPERHDR_VERSION=22.0.0
ARG HYPERHDR_TAG=v22.0.0.0
ARG TARGETARCH

RUN apt-get update && apt-get install -y --no-install-recommends curl ca-certificates && \
    rm -rf /var/lib/apt/lists/*

RUN case "${TARGETARCH}" in \
      amd64) DEB_ARCH="x86_64" ;; \
      arm64) DEB_ARCH="aarch64" ;; \
      arm)   DEB_ARCH="armhf" ;; \
      *)     echo "Unsupported TARGETARCH: ${TARGETARCH}" >&2; exit 1 ;; \
    esac && \
    curl -fsSL -o /tmp/hyperhdr.deb \
      "https://github.com/awawa-dev/HyperHDR/releases/download/${HYPERHDR_TAG}/HyperHDR-${HYPERHDR_VERSION}.bookworm-${DEB_ARCH}.deb"

FROM debian:bookworm-slim AS runtime
ENV DEBIAN_FRONTEND=noninteractive \
    QT_QPA_PLATFORM=offscreen \
    HYPERHDR_USERDATA=/config

RUN --mount=type=bind,from=downloader,source=/tmp/hyperhdr.deb,target=/tmp/hyperhdr.deb \
    apt-get update && \
    apt-get install -y --no-install-recommends \
      /tmp/hyperhdr.deb \
      ca-certificates \
      python3 \
      tini && \
    rm -rf /var/lib/apt/lists/* && \
    groupadd -g 10001 hyperhdr && \
    useradd -u 10001 -g 10001 -m -s /usr/sbin/nologin hyperhdr && \
    mkdir -p /config /opt/hyperhdr-bootstrap && \
    chown -R hyperhdr:hyperhdr /config /opt/hyperhdr-bootstrap

COPY --chown=hyperhdr:hyperhdr hyperhdr.config.json /opt/hyperhdr-bootstrap/hyperhdr.config.json
COPY --chmod=0755 entrypoint.sh /usr/local/bin/entrypoint.sh

USER hyperhdr
VOLUME ["/config"]
EXPOSE 8090 19400

HEALTHCHECK --interval=30s --timeout=5s --start-period=15s --retries=3 \
  CMD python3 -c "import urllib.request; urllib.request.urlopen('http://127.0.0.1:8090/', timeout=3)"

ENTRYPOINT ["/usr/bin/tini", "--"]
CMD ["/usr/local/bin/entrypoint.sh"]
