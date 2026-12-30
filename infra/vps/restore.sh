#!/usr/bin/env bash
# Restaura bancos a partir de arquivos já decifrados (*.dump). APAGA o conteúdo atual dos bancos.
#   No seu computador: age -d -i chave-backup.txt -o nankora_booking.dump nankora_booking.dump.age
#   Na VM:             ./restore.sh <pasta com os .dump>
set -euo pipefail

dir=${1:?uso: restore.sh <pasta com os .dump>}
read -r -p "Isto substitui os dados atuais. Digite RESTAURAR: " answer
[ "$answer" = RESTAURAR ] || exit 1

cd /opt/nankora/nankora-api
compose=(docker compose -f compose.prod.yaml --env-file /opt/nankora/.env)
"${compose[@]}" stop gateway booking assistant notification keycloak
for file in "$dir"/*.dump; do
  db=$(basename "$file" .dump)
  "${compose[@]}" exec -T postgres pg_restore -U nankora -d "$db" --clean --if-exists --single-transaction < "$file"
  echo "ok  $db"
done
"${compose[@]}" up -d
