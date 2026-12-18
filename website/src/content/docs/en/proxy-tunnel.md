---
slug: proxy-tunnel
group: ops-clients
title: Public HTTPS Exposure (Cloudflare / Caddy / Nginx)
lead: Forward only 127.0.0.1:5100 through an encrypted HTTPS reverse proxy or Cloudflare Named Tunnel with timeouts >= 120s.
headings:
  - id: cloudflare-tunnel
    text: Cloudflare Tunnel (~/.cloudflared/config.yml)
    level: 2
  - id: caddy-proxy
    text: Caddy Reverse Proxy (Caddyfile)
    level: 2
  - id: nginx-proxy
    text: Nginx Reverse Proxy (nginx.conf)
    level: 2
keywords:
  - cloudflare
  - cloudflared
  - tunnel
  - caddy
  - nginx
  - reverse proxy
  - https
  - trustCloudflareHeaders
  - timeout
---

<script>
	import Callout from '$lib/components/Callout.svelte';
</script>

<Callout tone="warn" title="Never Expose Port :5101">
Only forward <code>http://127.0.0.1:5100</code> to your public domain. Never proxy <code>:5101</code> to the public internet.
</Callout>

## Cloudflare Tunnel (~/.cloudflared/config.yml) {#cloudflare-tunnel}

```yaml
tunnel: <tunnel-uuid>
credentials-file: "/path/to/<tunnel-uuid>.json"

ingress:
  - hostname: haspra.example.com
    service: http://127.0.0.1:5100
    originRequest:
      keepAliveTimeout: 120s
      connectTimeout: 15s
  - service: http_status:404
```

## Caddy Reverse Proxy (Caddyfile) {#caddy-proxy}

```caddyfile
haspra.example.com {
    reverse_proxy 127.0.0.1:5100 {
        flush_interval -1
        transport http {
            read_timeout 180s
            write_timeout 180s
        }
    }
}
```

Reminder: When running Caddy directly without Cloudflare in front, set `"trustCloudflareHeaders": false` in `config.json`.

## Nginx Reverse Proxy (nginx.conf) {#nginx-proxy}

Use a complete TLS server block with buffering disabled and `180s` proxy timeouts. Also set `"trustCloudflareHeaders": false` in `config.json` when not behind Cloudflare.

```nginx
server {
    listen 443 ssl;
    http2 on;
    server_name haspra.example.com;

    # ssl_certificate     /etc/letsencrypt/live/haspra.example.com/fullchain.pem;
    # ssl_certificate_key /etc/letsencrypt/live/haspra.example.com/privkey.pem;

    client_max_body_size 2m;

    location / {
        proxy_pass http://127.0.0.1:5100;
        proxy_http_version 1.1;
        proxy_set_header Host $host;
        proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto $scheme;
        proxy_set_header Connection "";
        proxy_buffering off;
        proxy_read_timeout 180s;
        proxy_send_timeout 180s;
    }
}
```
