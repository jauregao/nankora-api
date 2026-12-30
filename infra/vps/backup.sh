#!/usr/bin/env bash
# Copia os quatro bancos, cifra e manda para o R2 (ADR 0010). A validade de 30 dias é regra do bucket (ADR 0028).
set -euo pipefail

root=/opt/nankora
value() { grep -E "^$1=" "$root/.env" | head -1 | cut -d= -f2-; }
recipient=$(value BACKUP_AGE_RECIPIENT)
[ -n "$recipient" ] || { echo "Falta BACKUP_AGE_RECIPIENT no .env." >&2; exit 1; }

export RCLONE_CONFIG_R2_TYPE=s3 RCLONE_CONFIG_R2_PROVIDER=Cloudflare RCLONE_CONFIG_R2_NO_CHECK_BUCKET=true
RCLONE_CONFIG_R2_ENDPOINT=$(value STORAGE_SERVICE_URL)
RCLONE_CONFIG_R2_ACCESS_KEY_ID=$(value BACKUP_ACCESS_KEY)
RCLONE_CONFIG_R2_SECRET_ACCESS_KEY=$(value BACKUP_SECRET_KEY)
export RCLONE_CONFIG_R2_ENDPOINT RCLONE_CONFIG_R2_ACCESS_KEY_ID RCLONE_CONFIG_R2_SECRET_ACCESS_KEY

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
stamp=$(date -u +%Y%m%dT%H%M%SZ)

for db in nankora_booking nankora_notification nankora_assistant keycloak; do
  docker compose -p nankora-prod exec -T postgres pg_dump -U nankora -Fc "$db" | age -r "$recipient" > "$work/$db.dump.age"
done
rclone copy "$work" "r2:$(value BACKUP_BUCKET)/$stamp"
echo "Backup $stamp enviado."
