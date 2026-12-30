#!/usr/bin/env bash
# Atualiza os dois repositórios e sobe a versão nova. Roda como o usuário deploy, na VM.
#   /opt/nankora/nankora-api/infra/vps/deploy.sh [branch]
set -euo pipefail

root=/opt/nankora
env_file=$root/.env
branch=${1:-main}
[ -f "$env_file" ] || { echo "Falta $env_file (copie de .env.prod.example)." >&2; exit 1; }

for repo in nankora-api nankora-web; do
  git -C "$root/$repo" fetch --prune origin
  git -C "$root/$repo" checkout -q "$branch"
  git -C "$root/$repo" merge --ff-only "origin/$branch"
done

cd "$root/nankora-api"
compose=(docker compose -f compose.prod.yaml --env-file "$env_file")
export WEB_DIR=$root/nankora-web
# Uma imagem de cada vez: a VM tem 2 núcleos.
for service in booking gateway assistant notification web; do "${compose[@]}" build "$service"; done
"${compose[@]}" up -d --remove-orphans
# A configuração do nginx é um arquivo montado: só vale depois de recriar o container.
"${compose[@]}" up -d --force-recreate --no-deps nginx
docker image prune -f >/dev/null
"${compose[@]}" ps
