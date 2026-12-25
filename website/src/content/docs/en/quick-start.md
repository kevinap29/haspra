---
slug: quick-start
group: getting-started
title: Quick Start (3 Commands)
lead: Install Haspra, run the interactive setup wizard, and start the background daemon in under two minutes with zero .NET runtime dependencies.
headings:
  - id: step-1-install
    text: 1. Install Binary (SHA-256 Verified)
    level: 2
  - id: step-2-setup
    text: 2. Interactive Setup Wizard
    level: 2
  - id: step-3-service
    text: 3. Start as Background Service
    level: 2
keywords:
  - install
  - setup
  - service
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

## 1. Install Binary (SHA-256 Verified) {#step-1-install}

Both installers automatically verify release checksums against `SHA256SUMS.txt`, install binaries to `PATH`, and run `xattr` + ad-hoc `codesign` on macOS.

```powershell
irm https://raw.githubusercontent.com/kevinap29/haspra/main/scripts/install.ps1 | iex
```

```bash
curl -fsSL https://raw.githubusercontent.com/kevinap29/haspra/main/scripts/install.sh | bash
```

## 2. Interactive Setup Wizard {#step-2-setup}

Run `haspra setup` to configure your public HTTPS domain (`PublicMcpUrl` & `AllowedHosts`), Cloudflare Named Tunnel config, initial workspace allowlist, and one-time OAuth 2.1 / Static PAT secrets.

```bash
haspra setup
```

<Callout tone="info" title="Save Your One-Time Credentials">
OAuth Client Secret and Static Bearer PAT (<code>haspra_live_*</code>) are printed once during setup and stored encrypted in <code>secrets.dat</code>.
</Callout>

## 3. Start as Background Service {#step-3-service}

```bash
haspra service install
# Or Linux system service:
sudo haspra service install
```

Open `http://127.0.0.1:5101` locally (or via SSH port forward `ssh -N -L 5101:127.0.0.1:5101 user@vps`), switch **Alerts: OFF** to **Alerts: ON**, and connect your AI client.
