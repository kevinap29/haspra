---
slug: quick-start
group: getting-started
title: Quick Start (3 Perintah)
lead: Instal Haspra, jalankan wizard setup interaktif, dan aktifkan daemon latar belakang dalam dua menit tanpa perlu menginstal .NET runtime.
headings:
  - id: step-1-install
    text: 1. Instal Binary (Terverifikasi SHA-256)
    level: 2
  - id: step-2-setup
    text: 2. Wizard Konfigurasi Interaktif
    level: 2
  - id: step-3-service
    text: 3. Jalankan sebagai Layanan Latar Belakang
    level: 2
  - id: step-4-doctor-stdio-docker
    text: 4. Diagnostik, Sinkronisasi Klien, --stdio & Docker (Opsional)
    level: 2
keywords:
  - instal
  - setup
  - service
  - doctor
  - clients sync
  - stdio
  - docker
  - ghcr
  - systemd
  - launchd
  - haspraw
  - powershell
  - sha-256
  - quick start
---

<script>
	import Callout from '#lib/components/Callout.svelte';
</script>

## 1. Instal Binary (Terverifikasi SHA-256) {#step-1-install}

Skrip instalasi otomatis memverifikasi checksum rilis terhadap `SHA256SUMS.txt`, memasang binary ke `PATH`, serta menjalankan `xattr` dan ad-hoc `codesign` di macOS.

```powershell
irm https://raw.githubusercontent.com/kevinap29/haspra/main/scripts/install.ps1 | iex
```

```bash
curl -fsSL https://raw.githubusercontent.com/kevinap29/haspra/main/scripts/install.sh | bash
```

## 2. Wizard Konfigurasi Interaktif {#step-2-setup}

Jalankan `haspra setup` untuk mengatur domain HTTPS publik (`PublicMcpUrl` & `AllowedHosts`), konfigurasi Cloudflare Named Tunnel, workspace awal, serta kredensial OAuth 2.1 / Static PAT.

```bash
haspra setup
```

<Callout tone="info" title="Simpan Kredensial Satu Kali">
OAuth Client Secret dan Static Bearer PAT (<code>haspra_live_*</code>) hanya dicetak satu kali saat setup dan disimpan terenkripsi di <code>secrets.dat</code>.
</Callout>

## 3. Jalankan sebagai Layanan Latar Belakang {#step-3-service}

```bash
haspra service install
# Atau layanan sistem Linux:
sudo haspra service install
```

Buka `http://127.0.0.1:5101` di browser lokal (atau via SSH tunnel `ssh -N -L 5101:127.0.0.1:5101 user@vps`), pantau telemetri **Token Savings (30d)**, aktifkan **Alerts: ON**, lalu sambungkan klien AI Anda.

## 4. Diagnostik, Sinkronisasi Klien, --stdio & Docker (Opsional) {#step-4-doctor-stdio-docker}

```bash
# Cek kesehatan config, secrets, SQLite WAL, port, Built-In SDLC pack & workspace
haspra doctor
haspra doctor --json

# Sinkronisasi opt-in agen/rule/skill SDLC bawaan ke 7 target IDE (terkelola SHA-256)
haspra clients sync --targets detected --dry-run

# Mode MCP --stdio lokal (nol port TCP terbuka, seluruh log ketat ke stderr)
haspra --stdio

# Atau jalankan langsung image OCI GHCR resmi (tanpa perlu instal lokal)
docker pull ghcr.io/kevinap29/haspra:1.1.6
docker run -i --rm -v haspra-data:/home/haspra/.config/haspra ghcr.io/kevinap29/haspra:1.1.6
```
