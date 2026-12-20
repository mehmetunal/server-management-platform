#!/bin/bash
# MSSQL (sistem.munal.com.tr:1433) uzaktan erisimini bu bilgisayarin o anki IP'sine acar.
# Onceki IP otomatik olarak cikar; yalnizca son kaydedilen IP baglanabilir.
# Dokploy API anahtari macOS Anahtar Zinciri'nde "dokploy-api" adiyla durur.
set -euo pipefail

KEY=$(security find-generic-password -s dokploy-api -w 2>/dev/null) || {
  echo "API anahtari bulunamadi. Bir kez su komutu calistir:"
  echo "  security add-generic-password -s dokploy-api -a \$USER -w"
  exit 1
}
IP=$(curl -fsS --max-time 10 https://api.ipify.org)
[[ $IP =~ ^[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo "IP alinamadi: $IP"; exit 1; }

read -r -d '' CFG <<EOF || true
# mssql-remote: 1433 yalnizca izinli IP'den. mssql-ip-kaydet.sh ile guncellenir.
tcp:
  routers:
    mssql-remote:
      entryPoints:
        - mssql
      rule: HostSNI(\`*\`)
      middlewares:
        - mssql-ip-allow
      service: mssql-remote
  middlewares:
    mssql-ip-allow:
      ipAllowList:
        sourceRange:
          - "$IP/32"
  services:
    mssql-remote:
      loadBalancer:
        servers:
          - address: "mssql-iokfme:1433"
EOF

BODY=$(python3 -c 'import json,sys; print(json.dumps({"path":"/etc/dokploy/traefik/dynamic/mssql-remote.yml","traefikConfig":sys.argv[1]}))' "$CFG")
CODE=$(curl -s -o /tmp/mssql-ip-resp.txt -w "%{http_code}" -X POST \
  "https://sistem.munal.com.tr/api/settings.updateTraefikFile" \
  -H "x-api-key: $KEY" -H "Content-Type: application/json" -d "$BODY")

if [[ $CODE == 200 ]]; then
  echo "Tamam: MSSQL artik yalnizca $IP adresinden baglanabilir."
else
  echo "Hata ($CODE):"; cat /tmp/mssql-ip-resp.txt; echo; exit 1
fi
