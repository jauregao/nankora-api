#!/usr/bin/env bash
# Cria a conta da área admin do app (realm nankora-admin), já com o segundo fator: sem ele o login é
# recusado e não há como cadastrá-lo pela tela. Rode na VM, com a pilha no ar:
#   ./admin-user.sh <usuario> <email>
# Pergunta a senha da conta e a de um administrador do Keycloak.
set -euo pipefail

user=${1:?uso: admin-user.sh <usuario> <email>}
email=${2:?uso: admin-user.sh <usuario> <email>}
[[ $user =~ ^[a-z0-9._-]+$ && $email =~ ^[^[:space:]\"\\]+@[^[:space:]\"\\]+$ ]] || { echo "Usuário ou e-mail inválido." >&2; exit 1; }

read -r -p "Administrador do Keycloak (realm master): " master
read -r -s -p "Senha dele: " master_password; echo
read -r -s -p "Senha da conta nova (12 ou mais, sem aspas nem barra invertida): " password; echo
[[ ${#password} -ge 12 && $password != *[\"\\]* ]] || { echo "Senha fora da regra." >&2; exit 1; }

# 32 letras e números: é o que o Keycloak guarda. O aplicativo recebe o mesmo valor em Base32.
secret=$(openssl rand -hex 16)

kc() { docker compose -p nankora-prod exec -T keycloak /opt/keycloak/bin/kcadm.sh "$@" --config /tmp/kcadm.cfg; }
# A configuração do kcadm guarda um token: sai junto com o script.
trap 'docker compose -p nankora-prod exec -T keycloak rm -f /tmp/kcadm.cfg >/dev/null 2>&1' EXIT

# As senhas vão por variável e por entrada padrão, para não aparecerem na lista de processos.
KC_CLI_PASSWORD=$master_password docker compose -p nankora-prod exec -T -e KC_CLI_PASSWORD keycloak \
  /opt/keycloak/bin/kcadm.sh config credentials --config /tmp/kcadm.cfg --server http://localhost:8080 --realm master --user "$master"

kc create users -r nankora-admin -f - <<JSON
{
  "username": "$user", "email": "$email", "emailVerified": true, "enabled": true,
  "firstName": "Admin", "lastName": "Nankora",
  "credentials": [
    { "type": "password", "value": "$password", "temporary": false },
    { "type": "otp", "userLabel": "Aplicativo autenticador",
      "secretData": "{\"value\":\"$secret\"}",
      "credentialData": "{\"subType\":\"totp\",\"digits\":6,\"period\":30,\"algorithm\":\"HmacSHA1\"}" }
  ]
}
JSON
kc add-roles -r nankora-admin --uusername "$user" --rolename admin
kc add-roles -r nankora-admin --uusername "$user" --cclientid realm-management --rolename view-events

echo
echo "Conta criada. No aplicativo autenticador, adicione uma chave manual (TOTP, 6 dígitos, 30 s):"
printf '%s' "$secret" | base32 | tr -d '='
