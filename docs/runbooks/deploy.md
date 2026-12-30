# Colocar no ar

VM ARM do Oracle Always Free, Cloudflare na frente, nginx como única porta de entrada.

```
*.nankora.app, nankora.app → Cloudflare → nginx :443
   /v1 /bff /signin-oidc* /signout-*   → gateway → booking, assistant
   resto                               → web (SSR)
   auth.nankora.app                    → keycloak
só internos: notification, postgres, kafka
```

Os nomes dos menus dos painéis podem mudar; o que importa é o valor de cada item.

## 1. Oracle Cloud

1. Ligue o MFA da conta. Crie tudo na **home region** e só recursos marcados **Always Free-eligible**.
2. Crie a chave no seu computador: `ssh-keygen -t ed25519 -f ~/.ssh/nankora_vm`.
3. Instância: shape `VM.Standard.A1.Flex`, **2 OCPU e 8 GB** (o grátis permite até 12; ver "Lembrar"), imagem Ubuntu 24.04 (aarch64), boot volume de 100 GB,
   com a chave pública acima. Se aparecer "Out of capacity", tente outro availability domain ou mais tarde.
4. Reserve um IP público e associe à instância.
5. Regras de entrada (NSG): TCP 80 e 443 **só das faixas de <https://www.cloudflare.com/ips-v4>**; TCP 22 só do seu IP
   (provisório, até o passo 6 do item 4). Apague qualquer regra 22 aberta para `0.0.0.0/0`. Não libere IPv6.

## 2. Cloudflare

1. MFA na conta. SSL/TLS: modo **Full (strict)**.
2. SSL/TLS → Origin Server → criar certificado para `nankora.app` e `*.nankora.app`. Guarde como `origin.pem` e
   `origin.key` (a chave aparece uma vez só).
3. Baixe a raiz do Origin CA (RSA) e o certificado do Authenticated Origin Pulls pela documentação da Cloudflare, como
   `origin_ca_root.pem` e `cloudflare_origin_pull_ca.pem`.
4. SSL/TLS → Origin Server → ligue **Authenticated Origin Pulls**.
5. Security: deixe o **Bot Fight Mode desligado** (ele barra chamadas legítimas do app).
6. Crie um token de API **Edit zone DNS** só para esta zona.

O certificado do Authenticated Origin Pulls padrão é o mesmo para todos os clientes da Cloudflare. A proteção vem da
soma dele com as faixas de IP e o nome do servidor.

## 3. E-mail e outros serviços

1. **Email Routing** (Cloudflare): `contato@nankora.app` encaminhando para o seu e-mail.
2. **Resend**: adicione `nankora.app` e aceite a configuração automática dos registros na Cloudflare (ou copie-os à mão,
   **sem proxy**). Espere o domínio ficar verificado e crie uma chave de envio. Plano grátis: 100 por dia, 3.000 por mês.
3. **R2**: dois buckets privados, `nankora-arquivos` e `nankora-backup`, com um token para cada (leitura e escrita de
   objetos, só naquele bucket). No de backup, regra de ciclo de vida apagando após 30 dias (ADR 0028).
4. **Turnstile**: um widget para `nankora.app`.
5. **Login com Google** (opcional): retorno
   `https://auth.nankora.app/realms/nankora/broker/google/endpoint`.
6. No seu computador, `age-keygen -o chave-backup.txt`. A linha `public key` vai para o `.env`; o arquivo fica
   guardado **fora da VM** (sem ele o backup não abre).

## 4. Preparar a VM

1. DNS, do seu computador (Git Bash, com `jq`): `CF_API_TOKEN=... ./infra/cloudflare/dns.sh nankora.app <ip>`.
2. Crie a chave do deploy: `ssh-keygen -t ed25519 -N "" -f ~/.ssh/nankora_deploy`.
3. Copie e rode o preparo:
   ```bash
   scp -i ~/.ssh/nankora_vm infra/vps/setup.sh ubuntu@<ip>:
   ssh -i ~/.ssh/nankora_vm ubuntu@<ip> "sudo DEPLOY_PUBKEY='$(cat ~/.ssh/nankora_deploy.pub)' bash setup.sh"
   ```
4. Cadastre as duas deploy keys que o script mostrar, sem permissão de escrita.
5. Envie os certificados e ajuste as permissões:
   ```bash
   scp -i ~/.ssh/nankora_vm origin.pem origin.key origin_ca_root.pem cloudflare_origin_pull_ca.pem ubuntu@<ip>:
   ssh -i ~/.ssh/nankora_vm ubuntu@<ip> "sudo install -m 644 *.pem /etc/nankora/certs/ && sudo install -m 600 origin.key /etc/nankora/certs/ && rm *.pem origin.key"
   ```
6. `sudo tailscale up` na VM, instale o Tailscale no seu computador, confirme que `ssh ubuntu@<nome-na-tailnet>`
   funciona e **só então** apague a regra da porta 22 na Oracle. No painel do Tailscale, desligue a expiração de chave
   da VM.

## 5. Primeiro deploy

Como `deploy` (`sudo -iu deploy`):

```bash
cd /opt/nankora
git clone github-api:jauregao/nankora-api.git
git clone github-web:jauregao/nankora-web.git
cp nankora-api/.env.prod.example .env && chmod 600 .env
nano .env          # preencha tudo; cada segredo com: openssl rand -hex 24
nankora-api/infra/vps/deploy.sh
```

A primeira subida compila tudo e demora. Confira os logs com
`docker compose -p nankora-prod logs -f <serviço>`.

O Keycloak importa os realms **só quando eles não existem**. Mudança posterior no realm (endereço, SMTP, fluxo) é feita
no console.

### Contas de administração

Túnel: `ssh -L 8081:localhost:8081 ubuntu@<nome-na-tailnet>` e abra <http://localhost:8081/admin/>.

1. Entre com `admin` e `KEYCLOAK_ADMIN_PASSWORD`. No realm `master`, crie um usuário seu com o papel `admin`, ligue o
   OTP nele e apague o `admin` inicial.
2. A conta da área admin do app é criada pelo script (no realm `nankora-admin`, uma conta sem segundo fator não entra
   nem consegue cadastrá-lo): na VM, `/opt/nankora/nankora-api/infra/vps/admin-user.sh <usuario> <email>`. Guarde a
   chave que ele mostra no aplicativo autenticador.
3. Entre em `https://nankora.app/admin` e confirme que o código é exigido.

### Backup

```bash
sudo cp /opt/nankora/nankora-api/infra/vps/nankora-backup.{service,timer} /etc/systemd/system/
sudo systemctl daemon-reload && sudo systemctl enable --now nankora-backup.timer
sudo systemctl start nankora-backup.service && journalctl -u nankora-backup.service -n 20
```

Para restaurar: baixe a pasta do R2, decifre com o `age` e use `infra/vps/restore.sh`. **Teste uma restauração antes do
piloto.**

## 6. Deploy pelo GitHub

No Tailscale, crie a tag `tag:ci`, permita que ela acesse a VM na porta 22 e gere um cliente OAuth com escopo de chaves
de autenticação para essa tag. No GitHub (`nankora-api`), crie o ambiente `producao` com os segredos
`TS_OAUTH_CLIENT_ID`, `TS_OAUTH_SECRET`, `DEPLOY_HOST` (nome na tailnet), `DEPLOY_SSH_KEY` (a chave privada do deploy)
e `DEPLOY_KNOWN_HOSTS` (saída de `ssh-keyscan <nome-na-tailnet>`, conferida com a chave da VM). O workflow **Deploy**
roda pela aba Actions.

## 7. Conferir

- [ ] `https://nankora.app` abre; a página de um estúdio abre em `<slug>.nankora.app`; nome inexistente dá 404.
- [ ] Cadastro, e-mail de confirmação (fora do spam), login e sair.
- [ ] Pedido com foto, chat e área admin com segundo fator.
- [ ] `contato@nankora.app` chega no seu e-mail.
- [ ] De fora, `nmap <ip>` não mostra 22, 5432, 9092 nem 8081; `curl -k https://<ip>` não responde.
- [ ] Depois de `sudo reboot`, tudo volta sozinho.
- [ ] Um backup foi restaurado com sucesso.
- [ ] No console da Oracle, só recursos Always Free.

## Antes do primeiro cliente real

- [ ] Ligar o faturamento no projeto do Gemini. Os [termos](https://aistudio.google.com/docs/terms) não permitem enviar
      dado pessoal ao plano grátis.

## Lembrar

- A VM ociosa pode ser recolhida se CPU, rede **e** memória ficarem abaixo de 20% por 7 dias. A pilha parada mediu cerca
  de 1,5 GB em 2026-12-30: com o sistema, uns 2 GB, que são 17% de 12 GB e 25% de 8 GB. Por isso 8 GB. Acompanhe o
  gráfico de memória no console na primeira semana.
- A VM é ponto único de falha; o deploy deixa o sistema fora por alguns segundos (ADR 0010).
