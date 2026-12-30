"""Monta o que só existe em produção: os realms sem usuários de desenvolvimento e o pacote de certificados.

Os realms saem dos mesmos arquivos do desenvolvimento, para não haver duas cópias para manter. Os segredos
continuam como ${VARIAVEL}: quem os troca é o Keycloak, na importação.
"""
import json
import os
from pathlib import Path

domain = os.environ["DOMAIN"]
site = f"https://{domain}"
source, out = Path("/realms-dev"), Path("/out")


def prepare(name, client_id, suffix):
    realm = json.loads((source / name).read_text(encoding="utf-8"))
    # Só ficam as contas dos serviços. Pessoas, com senha conhecida ou não, nunca vão para produção.
    realm["users"] = [u for u in realm.get("users", []) if "serviceAccountClientId" in u]
    client = next(c for c in realm["clients"] if c["clientId"] == client_id)
    client["redirectUris"] = [f"{site}/signin-oidc{suffix}"]
    client["attributes"]["post.logout.redirect.uris"] = f"{site}/signout-callback-oidc{suffix}"
    return realm


def save(name, realm):
    text = json.dumps(realm, ensure_ascii=False, indent=2)
    assert "localhost" not in text and "mailpit" not in text, f"{name}: sobrou endereço de desenvolvimento"
    (out / "realms").mkdir(exist_ok=True)
    (out / "realms" / name).write_text(text, encoding="utf-8")


site_realm = prepare("nankora-realm.json", "nankora-gateway", "")
site_realm["smtpServer"] = {
    "host": "${SMTP_HOST}",
    "port": "${SMTP_PORT}",
    "from": f"nao-responda@{domain}",
    "fromDisplayName": "Nankora",
    "replyTo": f"contato@{domain}",
    "starttls": "true",
    "auth": "true",
    "user": "${SMTP_USER}",
    "password": "${SMTP_PASSWORD}",
}
save("nankora-realm.json", site_realm)
save("nankora-admin-realm.json", prepare("nankora-admin-realm.json", "nankora-admin", "-admin"))

# Os serviços falam com o nginx pela rede interna, e o certificado dele é o Origin CA da Cloudflare, que
# o sistema não conhece. Este pacote é o do sistema mais essa raiz.
bundle = Path("/etc/ssl/certs/ca-certificates.crt").read_text() + Path("/certs/origin_ca_root.pem").read_text()
(out / "ca-bundle.crt").write_text(bundle)
print(f"Realms e certificados prontos para {domain}.")
