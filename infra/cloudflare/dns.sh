#!/usr/bin/env bash
# Cria ou atualiza os registros do site. Pode rodar de novo (ex.: a VM mudou de IP).
#   CF_API_TOKEN=... ./infra/cloudflare/dns.sh nankora.app <ip-da-vm>
# Token: "Edit zone DNS", só desta zona. Os registros de e-mail são do Resend e do Email Routing (ver o guia).
set -euo pipefail

domain=${1:?uso: dns.sh <dominio> <ip-da-vm>}
ip=${2:?uso: dns.sh <dominio> <ip-da-vm>}
: "${CF_API_TOKEN:?defina CF_API_TOKEN}"
command -v jq >/dev/null || { echo "Instale o jq." >&2; exit 1; }

api() {
  # O token vai por um arquivo temporário do curl, para não aparecer na lista de processos.
  curl -sS --fail-with-body -K <(printf 'header = "Authorization: Bearer %s"\n' "$CF_API_TOKEN") \
    -H 'Content-Type: application/json' "https://api.cloudflare.com/client/v4$1" "${@:2}"
}

zone=$(api "/zones?name=$domain" | jq -r '.result[0].id // empty')
[ -n "$zone" ] || { echo "O token não enxerga a zona $domain." >&2; exit 1; }

# upsert <tipo> <nome> <conteúdo> <proxy>
upsert() {
  local body id
  body=$(jq -nc --arg type "$1" --arg name "$2" --arg content "$3" --argjson proxied "$4" \
    '{type:$type, name:$name, content:$content, proxied:$proxied, ttl:1}')
  id=$(api "/zones/$zone/dns_records?type=$1&name=$2" | jq -r '.result[0].id // empty')
  if [ -n "$id" ]; then
    api "/zones/$zone/dns_records/$id" -X PUT --data "$body" >/dev/null
  else
    api "/zones/$zone/dns_records" -X POST --data "$body" >/dev/null
  fi
  echo "ok  $1 $2 -> $3"
}

upsert A "$domain" "$ip" true
# O curinga atende <slug>., auth. e www.: nenhum estúdio novo precisa de registro.
upsert A "*.$domain" "$ip" true
upsert TXT "_dmarc.$domain" "\"v=DMARC1; p=none; rua=mailto:contato@$domain\"" false
