# Deployment & GitOps Guide

> [!IMPORTANT]
> **Secret & IP Hygiene Policy:** This public repository contains zero real LAN IPs, tokens, or certificates. All examples use **RFC 5737** placeholder addresses (`192.0.2.x`). Private topology, SOPS/age secrets, and Samsung certificates live strictly in the independent sibling repository `tizen-hue-ambilight-ops/`.

---

## Dual-Repository Separation

| Concern | `tizen-hue-ambilight/` (Public) | `tizen-hue-ambilight-ops/` (Private) |
|---|---|---|
| License | `MIT` | `Proprietary` |
| Contents | Application source, `contracts/`, Dockerfiles, CI, docs | `.sops.yaml`, `secrets.env.sops`, `settings.yaml`, `deploy.local.env`, `tv-signing/`, `justfile` |
| Git Submodules | Forbidden (prevents `.gitmodules` leaks & `detached HEAD`) | Independent sibling folder under shared non-Git umbrella |

---

## CI/CD & Push-GitOps Flow

```mermaid
flowchart LR
    Code["tizen-hue-ambilight (GitHub Actions CI)"] -->|"1. Hygiene Audit + Pytest + xUnit + Vitest"| Images["Container Images (GHCR Private) + TV Artifacts"]
    Ops["tizen-hue-ambilight-ops (Local Operator)"] -->|"2. just build-tv (Docker BuildKit)"| Dist["./dist/tv (.tpk + .wgt)"]
    Ops -->|"3. sops -d secrets.env.sops | ssh umask 077"| LXC["Proxmox Docker LXC (192.0.2.10)"]
    Dist -->|"4. just deploy-tv (apps2samsung-cli / tizen + sdb)"| TV["Samsung 65QN90B (192.0.2.20)"]
```

---

## `just deploy-server` Execution Sequence

```mermaid
sequenceDiagram
    participant Op as "Operator Workstation"
    participant SOPS as "SOPS + age Key"
    participant LXC as "Proxmox LXC (192.0.2.10)"

    Op->>SOPS: sops -d --input-type dotenv --output-type dotenv secrets.env.sops
    SOPS-->>Op: Decrypted env stream (stdout only)
    Op->>LXC: ssh "umask 077; cat > /opt/stacks/tizen-hue-ambilight/.env"
    Op->>LXC: rsync docker-compose.yml, hyperhdr.config.json, settings.yaml
    Op->>LXC: docker compose up -d --build --remove-orphans
    LXC-->>Op: Healthcheck GET http://127.0.0.1:8765/api/v1/status -> 200 OK
```

---

## Container, Network & GHCR Checklists

1. **Proxmox LXC Binding & Memory Limits:**
   - Set `BIND_IP` in `.env` (or `deploy.local.env`) to the LXC LAN IP (or `0.0.0.0` behind an isolated VLAN/firewall).
   - Memory bounds enforced in `server-stack/docker-compose.yml`: `control-service` (`96m`) and `hyperhdr` (`256m`).
2. **Firewall Guidance:**
   - `control-service` (`8765/tcp`) and `hyperhdr` (`8090/tcp`, `19400/tcp`) do not implement user login screens for LAN convenience; restrict inbound access on the Proxmox host / LXC firewall (`DOCKER-USER` or Proxmox Datacenter Firewall) to your TV IP (`192.0.2.20`) and Home Assistant VM (`192.0.2.30`).
3. **HyperHDR First-Run Hue Pairing:**
   - Browse to `http://192.0.2.10:8090`, open *LED Hardware -> Philips Hue*, pair with your Hue Bridge (`192.0.2.40`), select your Hue Entertainment Area, and ensure **Entertainment API v2** is enabled.
   - Verify *Image Processing -> Black Border Detection* is **OFF** and *Network Services -> FlatBuffers HDR Tone Mapping* is **OFF**.
4. **GHCR Package Visibility:**
   - Before toggling `tizen-hue-ambilight` to `Public`, confirm in GitHub Packages that container images remain `Private` with *Inherit access from repository* disabled if desired.
