# syntax=docker/dockerfile:1.7

FROM python:3.12-slim AS builder
ENV PYTHONDONTWRITEBYTECODE=1 \
    PYTHONUNBUFFERED=1 \
    PIP_DISABLE_PIP_VERSION_CHECK=1

WORKDIR /build
RUN python -m venv /opt/venv
ENV PATH="/opt/venv/bin:$PATH"

COPY server-stack/control-service/pyproject.toml ./
COPY server-stack/control-service/src ./src
RUN pip install --no-cache-dir .

FROM builder AS test
RUN pip install --no-cache-dir ".[dev]"
COPY contracts ./contracts
COPY server-stack/control-service/tests ./tests
ENV CONFIG_SCHEMA_PATH=/build/contracts/config-schema.json
RUN pytest -v

FROM python:3.12-slim AS runtime
ENV PYTHONDONTWRITEBYTECODE=1 \
    PYTHONUNBUFFERED=1 \
    PATH="/opt/venv/bin:$PATH" \
    STATE_FILE_PATH=/app/data/state.json \
    CONFIG_SCHEMA_PATH=/app/contracts/config-schema.json

RUN groupadd -g 10001 appuser && \
    useradd -u 10001 -g 10001 -m -s /usr/sbin/nologin appuser && \
    mkdir -p /app/data /app/contracts && \
    chown -R appuser:appuser /app

WORKDIR /app
COPY --from=builder /opt/venv /opt/venv
COPY --chown=appuser:appuser contracts/config-schema.json /app/contracts/config-schema.json
COPY --chown=appuser:appuser server-stack/control-service/src /app/src

ENV PYTHONPATH=/app/src
USER appuser
EXPOSE 8765

HEALTHCHECK --interval=20s --timeout=5s --start-period=10s --retries=3 \
  CMD python -c "import urllib.request; urllib.request.urlopen('http://127.0.0.1:8765/api/v1/status', timeout=3)"

CMD ["uvicorn", "control_service.main:app", "--host", "0.0.0.0", "--port", "8765"]
