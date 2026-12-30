#!/usr/bin/env bash
# Prepara uma VM Ubuntu 24.04 (ARM) nova. Pode rodar de novo.
#   sudo DEPLOY_PUBKEY="ssh-ed25519 AAAA... deploy" ./setup.sh
# Antes: confirme que você entra na VM por chave SSH, porque a senha é desligada aqui.
set -euo pipefail

[ "$(id -u)" = 0 ] || { echo "Rode com sudo." >&2; exit 1; }
: "${DEPLOY_PUBKEY:?defina DEPLOY_PUBKEY (chave pública usada pelo GitHub Actions)}"
[ -s "/home/${SUDO_USER:-ubuntu}/.ssh/authorized_keys" ] ||
  { echo "Sem chave SSH autorizada para ${SUDO_USER:-ubuntu}: você ficaria de fora." >&2; exit 1; }

export DEBIAN_FRONTEND=noninteractive
apt-get update
apt-get install -y ca-certificates curl git jq age rclone unattended-upgrades

# Repositórios oficiais do Docker e do Tailscale.
. /etc/os-release
install -d -m 0755 /etc/apt/keyrings
curl -fsSL https://download.docker.com/linux/ubuntu/gpg -o /etc/apt/keyrings/docker.asc
echo "deb [arch=$(dpkg --print-architecture) signed-by=/etc/apt/keyrings/docker.asc] https://download.docker.com/linux/ubuntu $VERSION_CODENAME stable" \
  > /etc/apt/sources.list.d/docker.list
curl -fsSL "https://pkgs.tailscale.com/stable/ubuntu/$VERSION_CODENAME.noarmor.gpg" -o /usr/share/keyrings/tailscale-archive-keyring.gpg
curl -fsSL "https://pkgs.tailscale.com/stable/ubuntu/$VERSION_CODENAME.tailscale-keyring.list" -o /etc/apt/sources.list.d/tailscale.list
apt-get update
apt-get install -y docker-ce docker-ce-cli containerd.io docker-buildx-plugin docker-compose-plugin tailscale

# Atualizações de segurança sozinhas.
printf 'APT::Periodic::Update-Package-Lists "1";\nAPT::Periodic::Unattended-Upgrade "1";\n' \
  > /etc/apt/apt.conf.d/20auto-upgrades

# SSH só por chave. O nome começa com 00 porque vale o primeiro valor lido.
cat > /etc/ssh/sshd_config.d/00-nankora.conf <<'CONF'
PasswordAuthentication no
KbdInteractiveAuthentication no
PermitRootLogin no
CONF
sshd -t
systemctl reload ssh

# O compilador .NET e o Angular rodam aqui: uma folga de memória em disco.
if ! swapon --show | grep -q /swapfile; then
  fallocate -l 4G /swapfile && chmod 600 /swapfile && mkswap /swapfile && swapon /swapfile
  echo '/swapfile none swap sw 0 0' >> /etc/fstab
fi

[ -f /etc/docker/daemon.json ] ||
  echo '{ "log-driver": "json-file", "log-opts": { "max-size": "10m", "max-file": "3" } }' > /etc/docker/daemon.json
systemctl enable --now docker

# Usuário do deploy. Estar no grupo docker equivale a ser root: a chave dele é tão sensível quanto a sua.
id deploy >/dev/null 2>&1 || useradd --create-home --shell /bin/bash deploy
usermod -aG docker deploy
install -d -m 700 -o deploy -g deploy /home/deploy/.ssh
touch /home/deploy/.ssh/authorized_keys
grep -qxF "$DEPLOY_PUBKEY" /home/deploy/.ssh/authorized_keys || echo "$DEPLOY_PUBKEY" >> /home/deploy/.ssh/authorized_keys
chown deploy:deploy /home/deploy/.ssh/authorized_keys && chmod 600 /home/deploy/.ssh/authorized_keys

install -d -o deploy -g deploy /opt/nankora
install -d -m 750 -g deploy /etc/nankora/certs

# Os dois repositórios são privados: uma chave só de leitura para cada (o GitHub não deixa repetir).
for repo in api web; do
  key=/home/deploy/.ssh/github-$repo
  [ -f "$key" ] || sudo -u deploy ssh-keygen -q -t ed25519 -N '' -C "vm-nankora-$repo" -f "$key"
  grep -q "Host github-$repo\$" /home/deploy/.ssh/config 2>/dev/null ||
    printf 'Host github-%s\n  HostName github.com\n  User git\n  IdentityFile %s\n  IdentitiesOnly yes\n' "$repo" "$key" \
      >> /home/deploy/.ssh/config
done
chown deploy:deploy /home/deploy/.ssh/config

# As regras de firewall que vêm na imagem da Oracle ficam como estão (não usar UFW). Quem limita a
# entrada são as regras da rede na Oracle; porta publicada pelo Docker não passa pelas regras do host.

echo
echo "Pronto. Falta:"
echo "  1. sudo tailscale up"
echo "  2. Em cada repositório do GitHub, adicionar como deploy key (sem escrita):"
for repo in api web; do echo "     nankora-$repo: $(cat /home/deploy/.ssh/github-$repo.pub)"; done
