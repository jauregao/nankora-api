# 0033. Área admin: realm próprio, segundo fator e auditoria

- **Status:** Proposto
- **Data:** 2026-12-29

## Contexto

A administração atravessa estúdios: acompanha os tatuadores, suspende por abuso e libera o piloto ([0023](0023-piloto-por-convite.md)). Até aqui era um papel `admin` no mesmo realm do site, só com senha.

## Decisão

**Identidade**

- Realm `nankora-admin`, separado: sem cadastro, login social nem recuperação por e-mail. O papel e o usuário `admin` saem do realm do site.
- O segundo fator é obrigatório no próprio fluxo de login (passkey, código do aplicativo ou código de recuperação). Conta sem segundo fator não entra. A concessão direta por senha é negada.
- Os serviços só aceitam em `/v1/admin` um token desse realm, com o papel `admin` e emitido para o cliente `nankora-admin`. O mesmo token não vale nas rotas do tatuador nem do cliente.

**Sessão**

- O mesmo Gateway, com um segundo cookie (`nankora.admin`, `SameSite=Strict`) e um segundo cliente OIDC. Cai com 15 minutos parada ou em 8 horas; o token de acesso dura 5 minutos.
- Suspender e reativar pedem um login de até 5 minutos. Fora disso, a resposta é `401` com `type: "urn:nankora:step-up-required"` e a pessoa entra de novo.
- A área é o mesmo app Angular, em `/admin`, carregada só para quem a abre.

**Dados**

- O acesso entre estúdios é explícito: a lista vem das tabelas sem RLS e, para o nome de quem tatua, o serviço abre uma transação por estúdio. A RLS continua ligada em todo o caminho dos tatuadores.
- A administração vê conta e estúdio. Não vê pedidos, clientes, conversas nem a chave Pix.
- Cada ação entra em `admin_audit`, que só aceita inclusão: a aplicação não tem `UPDATE` nem `DELETE`, e um gatilho recusa até o dono da tabela.
- A suspensão grava `tenants.blocked_at`: a página responde `404` com `urn:nankora:studio-offline` e o painel, `403` com `urn:nankora:studio-suspended`. Liberar o piloto de novo não a desfaz. O motivo fica só na auditoria.

## Consequências

- A conta de produção precisa ser criada já com o segundo fator (API de administração ou `kcadm`): as ações obrigatórias do Keycloak rodam depois do fluxo que o exige.
- Um Keycloak de desenvolvimento já criado precisa importar o realm novo.
- As entradas que falharam ficam nos eventos do Keycloak, não na auditoria do app.
- Cada serviço tem uma rota interna (`/internal/v1/dead-letters`) para contar e reprocessar a própria fila morta. O Booking chama as dos outros com o token de quem está na área admin; o gateway não as expõe. Para isso o Notification passou a ter HTTP (porta 5293), só para essa rota e o `/health`.
- Reprocessar entra na auditoria. A área admin vê só quantidades, nunca o conteúdo das mensagens.

## Alternativas

- **Gateway, app e endereço separados** (`admin.nankora.app`): isola mais, mas duplica build e deploy. Pode vir depois sem mudar a API.
- **Papel no mesmo realm com MFA condicional:** um erro de configuração no realm público alcançaria a administração.
