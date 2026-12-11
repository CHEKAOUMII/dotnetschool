# Migration Plan: Switch Pencil2 to `https://nibras.flashhub.net/` & Remove WireGuard

## Current Verified State (2026-12-10)

- **Server:** `ubuntu@51.170.137.227` (OCI `af-casablanca-1`)
- **Live Pencil2 endpoint:** `https://10.254.21.1/healthz` via WireGuard tunnel `Pencil2-Production` (`HTTP/1.1 200 OK`, `{"status":"ok","provider":"PostgreSql"}`)
- **DNS (`nibras.flashhub.net`):** currently points to `105.157.176.97` (local ZTE router IP — must be updated to `51.170.137.227`)
- **Ports on `51.170.137.227`:**
  - TCP `22` (SSH): Open
  - TCP `80`: Closed
  - TCP `443`: Closed
  - TCP `5432` (PostgreSQL): Closed (**must remain closed**)

> [!IMPORTANT]
> Keep WireGuard running until **Step 3** confirms public HTTPS on `https://nibras.flashhub.net/healthz` works with a trusted Let's Encrypt certificate.

---

## Step 1 — Update DNS in Dynu

1. In the Dynu **DNS Records** table for `nibras.flashhub.net`, edit the record:
   - `A | nibras.flashhub.net | 105.157.176.97`
2. Change **IPv4 Address** to `51.170.137.227` and save (keep TTL `120`).
3. Remove the unused `*.nibras.flashhub.net` (`A` and `AAAA`) wildcard records (or update the `A` wildcard to `51.170.137.227` if needed).
4. Ensure no Dynu DDNS updater client is running on a home/office PC (otherwise it will overwrite `51.170.137.227` back to the local ISP IP).

---

## Step 2 — OCI Firewall & Ubuntu Server (`ubuntu@51.170.137.227`)

### 2.1 Oracle Cloud (OCI) VCN Security List
Add Ingress Rules on the server's VCN Security List (or Network Security Group):
- **TCP `80`** from `0.0.0.0/0` (required for Let's Encrypt ACME HTTP-01 challenge & HTTP→HTTPS redirect)
- **TCP `443`** (and optional **UDP `443`** for HTTP/3) from `0.0.0.0/0`
- Keep **TCP `5432` closed**

### 2.2 Ubuntu `ufw`, `.env`, and Caddy
SSH into `ubuntu@51.170.137.227`:

```bash
sudo ufw allow 80/tcp
sudo ufw allow 443/tcp
sudo ufw status
```

In `deploy/postgresql/.env` (keep `chmod 600 .env`):
- Set `PENCIL2_DOMAIN=nibras.flashhub.net`
- Set `PENCIL2_CADDY_TLS_MODE=default` *(switches Caddy from internal CA to automatic public Let's Encrypt TLS)*
- Comment out or remove `PENCIL2_WIREGUARD_IP`
- Verify `MOROCCO_SYNC_MODE` (in `backup.sh`) does not rely on a WireGuard-only `lan_mirror` target before disabling WireGuard.

Validate config and recreate Caddy using **only** `docker-compose.yml` (dropping `docker-compose.wireguard.yml`):

```bash
cd /opt/pencil2/production/deploy/postgresql   # adjust to your server checkout path
./scripts/verify-production-config.sh
docker compose -f docker-compose.yml --profile app up -d --force-recreate caddy
docker logs -f pencil2-proxy
```

Confirm in `pencil2-proxy` logs that Let's Encrypt issued a valid certificate for `nibras.flashhub.net`.

---

## Step 3 — Verify Public HTTPS Before Touching WireGuard

Run these checks from the Windows PC before disabling WireGuard:

```powershell
Resolve-DnsName nibras.flashhub.net
curl.exe -sS -i https://nibras.flashhub.net/healthz
Test-NetConnection -ComputerName 51.170.137.227 -Port 5432
```

Expected results:
1. `Resolve-DnsName` returns `A 51.170.137.227`.
2. `curl.exe` returns `HTTP/1.1 200 OK` and `{"status":"ok","provider":"PostgreSql",...}` with a **trusted public Let's Encrypt certificate** (zero SSL errors, no `--ssl-no-revoke` flag).
3. Port `5432` reports `TcpTestSucceeded : False`.

---

## Step 4 — Update Local Windows App, Config & Repo

1. Update `dotnet/src/Pencil2.App/appsettings.json`:
   ```json
   {
     "ServerPilot": {
       "Enabled": true,
       "BaseUrl": "https://nibras.flashhub.net/",
       "IdleLockMinutes": 15,
       "AllowedOrigins": [
         "https://nibras.flashhub.net"
       ],
       "CertificateSpkiPinsSha256Base64": []
     },
     "Serilog": {
       "MinimumLevel": "Information"
     }
   }
   ```
2. Update `C:\Users\cheka\AppData\Local\Pencil2\pilot-login.json`:
   ```json
   {"serverUrl":"https://nibras.flashhub.net/","userName":"admin@pencil2.local"}
   ```
3. Update `AGENTS.md` to reference `https://nibras.flashhub.net/` instead of `https://10.254.21.1/`.
4. Rebuild the canonical desktop executable so `Pencil2 (PostgreSQL Server).lnk` picks up the new config:
   ```powershell
   dotnet build dotnet/src/Pencil2.App/Pencil2.App.csproj
   ```
5. *(Optional — for sharing with colleagues)* Package a self-contained `win-x64` build locked to `https://nibras.flashhub.net`:
   ```powershell
   .\dotnet\package-win-x64.ps1 -WebView2InstallerPath <path-to-webview2-installer> -AllowedServerOrigins "https://nibras.flashhub.net"
   ```

---

## Step 5 — Cut Over & Remove WireGuard Safely

1. **Temporarily deactivate** the `Pencil2-Production` tunnel in Windows WireGuard (do **not** uninstall yet).
2. With WireGuard off, verify:
   - Opening `Pencil2 (PostgreSQL Server).lnk` logs in cleanly against `https://nibras.flashhub.net/`.
   - SSH to `ubuntu@51.170.137.227` works normally without WireGuard.
3. **Once both succeed:**
   - **Windows PC:** Delete the `Pencil2-Production` tunnel and uninstall WireGuard. Optionally remove the old `Caddy Local Authority` root certificate from the Windows Trusted Root store.
   - **Ubuntu server:** Stop and disable WireGuard (`sudo systemctl disable --now wg-quick@wg0` — or the active `wg*` unit), then close the WireGuard UDP listen port in `ufw` and the OCI VCN Security List.

---

## Rollback

If public HTTPS or certificate issuance fails at any point before Step 5.3:
1. Reactivate `Pencil2-Production` in Windows WireGuard.
2. On the Ubuntu server, restore `.env` and re-apply the WireGuard override:
   ```bash
   docker compose -f docker-compose.yml -f docker-compose.wireguard.yml --profile app up -d --force-recreate caddy
   ```
