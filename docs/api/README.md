# Contrato da API

Combinado antes de cada etapa, para o front e o back andarem em paralelo. O navegador fala só com o gateway.

## Sessão

| Rota | Para quê |
|---|---|
| `GET /bff/login?returnUrl=/caminho` | Abre o login; volta para um caminho do próprio site |
| `GET /bff/register?returnUrl=/caminho&login_hint=` | Abre o cadastro, de cliente ou de tatuador; depois de confirmar o e-mail, volta como o login. `login_hint` (opcional, até 254 caracteres) preenche o e-mail |
| `GET /bff/user` | `200` com quem está logado, `401` sem sessão |
| `GET <logoutUrl>` | Sai, usando o `logoutUrl` de `/bff/user` |

```json
{ "name": "Ana Dev", "logoutUrl": "/bff/logout?sid=...", "roles": [] }
```

`name` é o nome do cadastro; sem ele, o nome de usuário.

As contas do site não têm papel. Tatuador é quem tem estúdio (ADR 0025), e o estúdio não vem no token: a mesma conta pode ser cliente e tatuador. A administração tem sessão própria, em [Área admin](#área-admin-adr-0033).

## Estúdio do tatuador

`GET /v1/studio/me`: `200` para quem tem estúdio, `401` sem sessão, `403` sem estúdio ou sem acesso. Suspenso pela administração, o `403` vem com `type: "urn:nankora:studio-suspended"`.

```json
{ "slug": "ana", "displayName": "Ana Tattoo", "published": true }
```

`published` (etapa 2) é `false` até o formulário de liberação ser enviado. Enquanto isso, o painel mostra o formulário e `/v1/public/{slug}` responde `404`.

`PUT /v1/studio/me` (etapa 1): cria o estúdio de quem pediu pelo botão "Criar meu estúdio". Sem corpo. Pode repetir: nunca cria dois.

| Resposta | Quando |
|---|---|
| `201` com o estúdio | criou agora |
| `200` com o estúdio | já existia |
| `403` | com e-mail não confirmado |
| `403` com `type: "pilot_closed"` | e-mail sem convite (o pedido fica pendente) ou acesso revogado |

O `slug` e o nome nascem do e-mail e do cadastro e são provisórios: o formulário da etapa 2 escolhe os definitivos. O front só chama esta rota quando a pessoa clica no botão, nunca sozinho.

## Página pública

`GET /v1/public/{slug}`, sem sessão: `{ slug, displayName, bio, timeZone, bodyParts, city, instagram, careBefore }`. Cidade, Instagram e cuidados antes da sessão vêm do formulário de liberação e podem faltar. Preços e chave Pix não saem daqui. Estúdio suspenso pela administração responde `404` com `type: "urn:nankora:studio-offline"`.

## Área admin (ADR 0033)

Sessão própria, do realm `nankora-admin`, com segundo fator. A sessão do site não vale aqui, nem esta vale fora de `/v1/admin`.

| Rota | Para quê |
|---|---|
| `GET /bff/admin/login?returnUrl=&again=true` | Entrada. `again=true` pede senha e segundo fator de novo |
| `GET /bff/admin/user` | `{ name, email, logoutUrl }` ou `401` |
| `GET /bff/admin/security` | `{ sessions, factors, signIns }`. `signIns` é `null` sem o papel `view-events` |
| `DELETE /bff/admin/security/sessions/{id}` | Encerra uma sessão; sem `{id}`, todas menos a atual. Pede `X-CSRF` |
| `GET /bff/admin/login?action=` | `webauthn-register`, `CONFIGURE_TOTP`, `CONFIGURE_RECOVERY_AUTHN_CODES` ou `delete_credential:{id}`, pedindo o login de novo |
| `GET <logoutUrl>` | Sai |
| `POST /v1/admin/session` | Registra a entrada na auditoria, uma vez por login |
| `GET /v1/admin/overview` | `{ studios: { online, draft, suspended, revoked }, pilotPending, deadLetters, at }`; `deadLetters` é `[{ name, messages, oldest, reason }]`, a fila morta de cada serviço: quantas são, quando a mais antiga foi enviada e o tipo do erro mais frequente, nunca a mensagem dele (`messages` nulo se o serviço não responder) |
| `GET /v1/admin/studios?status=&q=&page=` | 20 por página: `{ items: [{ id, name, owner, slug, status, since }], counts, page, hasNext, total }` |
| `GET /v1/admin/studios/names` | `[{ id, name }]`, para o filtro da auditoria |
| `GET /v1/admin/studios/{id}` | `{ id, name, owner, email, slug, city, status, publishedAt, blockedAt, timeline }` |
| `POST /v1/admin/studios/{id}/suspend` | `{ "reason": "...", "confirm": "<endereço>" }`. `204`; `409` já suspenso |
| `POST /v1/admin/studios/{id}/unsuspend` | `{ "reason": "..." }`. `204`; `409` não estava suspenso |
| `GET /v1/admin/audit?days=30&action=&studio=&page=` | 50 por página, só leitura |
| `GET /v1/admin/audit.csv` | Os mesmos filtros, em CSV |
| `GET /v1/admin/system` | Serviços, filas mortas e mensagens do assistente no mês. `null` quando não há como saber |
| `POST /v1/admin/system/dead-letters/{queue}/replay` | Reprocessa a fila morta de `Booking`, `Notification` ou `Assistant`: `{ "messages": n }`, com registro na auditoria; `503` se o serviço não responder |
| `GET /v1/admin/assistant/usage` | Do Assistant: mensagens do mês por estúdio |

Suspender e reativar pedem um login de até 5 minutos: senão, `401` com `type: "urn:nankora:step-up-required"`.

### Piloto por convite

ADR 0023. O e-mail vai no corpo, nunca na URL.

| Rota | Para quê |
|---|---|
| `GET /v1/admin/pilot` | Até 200 e-mails, pendentes primeiro, com a contagem de reservas de cada estúdio |
| `POST /v1/admin/pilot/approve` | `{ "email": "..." }`: convida ou reativa. `204` |
| `POST /v1/admin/pilot/revoke` | `{ "email": "..." }`: fecha o painel e tira a página do ar. `204` |

## Formulário de liberação (etapa 2)

Todas exigem sessão com estúdio e valem só para o próprio estúdio.

| Rota | Para quê |
|---|---|
| `GET /v1/studio/onboarding` | Rascunho salvo, ou os valores iniciais |
| `PUT /v1/studio/onboarding` | Salva o rascunho inteiro, incompleto ou não. `409` se já foi enviado |
| `GET /v1/studio/onboarding/slug?value=` | Diz se o endereço está livre |
| `POST /v1/studio/onboarding/preview` | Simula um orçamento com os preços digitados |
| `POST /v1/studio/onboarding/submit` | Confere tudo, publica e libera o painel. `{ "confirmed": true }` |
| `PUT` `GET` `DELETE /v1/studio/onboarding/photo` | Foto ou logo do estúdio (campo `photo`, JPG ou PNG até 5 MB, sem metadados). Só o dono vê; `GET` sem foto responde 404 |

```json
{
  "submitted": false,
  "step": 3,
  "updatedAt": "2026-12-28T14:39:00Z",
  "data": {
    "displayName": "Corvo Tattoo", "city": "Recife", "slug": "corvo", "instagram": null, "bio": null, "minimumAge": 18,
    "prices": { "minimumPrice": 200, "pricePerCm2": 4, "colorExtraPercent": 30, "shadingExtraPercent": 20,
                "cm2PerHour": 60, "rangePercent": 15, "bodyParts": { "antebraco": 0, "costela": 30 } },
    "deposit": { "pixKeyType": "email", "pixKey": "pix@exemplo.com", "pixName": "Marina Alves",
                 "type": "percent", "value": 30, "deadlineHours": 48 },
    "schedule": { "days": [{ "day": 2, "from": "10:00", "to": "19:00" }], "lunchFrom": "12:30", "lunchTo": "13:30",
                  "breakMinutes": 30, "noticeDays": 2, "replyDays": 3 },
    "care": { "before": null, "after": null, "warnings": null },
    "policies": { "reschedule": null, "cancel": null, "noShow": null, "faq": [{ "question": "Dói?", "answer": "Varia." }] }
  }
}
```

- `PUT` recebe `{ "step": 3, "data": { ... } }` e responde `{ "updatedAt": "..." }`. Qualquer campo pode faltar. `day` vai de `0` (domingo) a `6`.
- `pixKeyType`: `cpf`, `phone`, `email` ou `random`. `type` do sinal: `percent` (1 a 100) ou `fixed` (R$). `deadlineHours`: `24`, `48` ou `72`.
- Endereço: `{ "available": false, "reason": "taken", "suggestions": ["corvotattoo"] }`, com `reason` `invalid`, `reserved`, `taken` ou `null`. São de 3 a 40 letras minúsculas, números e hífen.
- Simulação: recebe o objeto `prices` e responde `{ "bodyPart": "antebraco", "widthCm": 10, "heightCm": 15, "minPrice": 510, "maxPrice": 690, "estimatedMinutes": 150 }`.
- Envio: `200` com o estúdio. `400` com `errors` pelo caminho do campo (`deposit.pixKey`, `schedule.days`). `409` se já foi enviado ou se o endereço acabou de ser tomado.

Obrigatórios para enviar: `displayName`, `city`, `slug`, `minimumAge` (18 ou mais), todos os preços com ao menos uma parte do corpo, o `deposit` inteiro e ao menos um dia em `schedule.days`, além de `noticeDays` e `replyDays`.

## Pedidos de orçamento (ADR 0024)

Do cliente, com sessão e e-mail confirmado. Só os próprios pedidos; os dos outros respondem `404`.

- `POST /v1/orders/{slug}` (`multipart/form-data`, `Idempotency-Key` opcional): campo `data` com o JSON `clientName` (nome civil), `socialName` (opcional), `phone`, `birthDate` (`2000-01-31`), `idea`, `bodyPart`, `widthCm`, `heightCm`, `color`, `shading`; até 3 arquivos em `photos`, JPG ou PNG de até 5 MB. `201`; `409` com 5 pedidos abertos no estúdio. O e-mail vem da conta. `400` se a idade não atingir o mínimo do estúdio.
- `GET /v1/orders` e `GET /v1/orders/{id}`.
- `POST /v1/orders/{id}/reply` (`multipart`: `text` e `photos`): só em `InfoPedida`; volta a `Enviado`.
- `GET /v1/orders/{id}/photos/{n}`.

Do tatuador, só do próprio estúdio.

- `GET /v1/studio/orders?page=&status=`: `items` e `counts` por situação. `status` aceita várias, separadas por vírgula.
- `GET /v1/studio/orders/{id}` e `.../photos/{n}`.
- `POST .../{id}/approve` `{ price, minutes, message?, sessions? }`: `price` dentro de `minPrice`–`maxPrice`; `minutes` de 30 a 720, de 30 em 30; `sessions` é o número de sessões do projeto (1 se omitido).
- `POST .../{id}/ask` `{ text }` e `POST .../{id}/reject` `{ text }`.

Transição que não vale mais responde `409`.

`clientName` é o nome social, se houver. `legalName` (o civil, só quando difere) vem sempre para o cliente e, para o estúdio, só com comprovante em análise (ADR 0029). `phone` e `birthDate` vêm nos dois.

Cada pedido traz `bookBy` (até quando marcar, só em `Aprovado`) e `booking`, nulo ou `{ id, status, startsAt, endsAt, deposit, proofDeadline, rejectionNote }`, com `status` `EmAnalise`, `Confirmada` ou `Recusada`. As horas vêm no fuso do estúdio.

## Marcar o horário (ADR 0026)

Do cliente, só no próprio pedido.

- `GET /v1/orders/{id}/availability`: só em `Aprovado`. `{ minutes, timeZone, deposit: { amount, pixKeyType, pixKey, pixName }, days: [{ date, starts }] }`.
- `POST /v1/orders/{id}/booking` (`multipart`: `startsAt`, um dos `starts`, e `file`, JPEG, PNG ou PDF de até 5 MB; `Idempotency-Key` opcional). Devolve o pedido em `EmAnalise`. `409` se o horário não estiver mais livre.
- `POST /v1/orders/{id}/proof` (`multipart`: `file`): só em `ComprovanteRecusado`, até `proofDeadline`.
- `GET /v1/orders/{id}/proof`: baixa o comprovante enviado.

Do tatuador, sobre a reserva do próprio estúdio.

- `GET /v1/bookings?page=`: `items` (com `orderId`), `page` e `hasNext`.
- `GET /v1/bookings/{id}/proof`: baixa o comprovante.
- `POST /v1/bookings/{id}/approve`: confirma a sessão.
- `POST /v1/bookings/{id}/reject` `{ text }`, de 1 a 500 caracteres. O cliente tem 24 horas para reenviar, sem passar do início da sessão.

## Painel e sessões (ADR 0027)

Do tatuador, só do próprio estúdio. As horas vêm no fuso do estúdio; as enviadas são um instante com deslocamento, como os de `/v1/studio/slots`.

| Rota | Para quê |
|---|---|
| `GET /v1/studio/home` | Comprovantes para conferir, pedidos sem resposta, sessões de hoje e resumo da semana. `openOrders` diz se há pedido em andamento, em qualquer data |
| `GET /v1/studio/calendar?month=2027-01` | `{ month, timeZone, sessions, blocks }` |
| `GET /v1/studio/slots?date=&minutes=` | Horários livres num dia, sem a antecedência mínima |
| `POST /v1/studio/sessions/{id}/reschedule` | `{ startsAt }`: propõe um horário; vale quando o cliente aceita |
| `POST /v1/studio/sessions/{id}/cancel` | `{ reason }`, até 500 caracteres |
| `POST /v1/studio/sessions/{id}/complete` e `.../no-show` | Depois que a sessão começou |
| `POST /v1/studio/orders/{id}/sessions` | `{ startsAt }`: marca a próxima sessão de um projeto |
| `POST /v1/studio/blocks` | `{ from, to, fromTime?, toTime?, note? }`, até 90 dias. `409` se houver sessão no período |
| `DELETE /v1/studio/blocks/{id}` | Desbloqueia |

Do cliente, só no próprio pedido.

| Rota | Para quê |
|---|---|
| `POST /v1/orders/{id}/reschedule` | `{ sessionId, accept }`: aceita o horário proposto ou fica com o atual |

Cada pedido traz também `sessions`, `history` (as sessões) e `released` (o prazo do comprovante passou, o horário foi liberado e o cliente ainda não marcou outro).

## O que o cliente muda no pedido

Só o dono do pedido; os três `POST` devolvem o pedido atualizado e avisam o tatuador por e-mail.

| Rota | O que faz |
|---|---|
| `POST /v1/orders/{id}/decline` | `{ text }` opcional com o motivo, até 500 caracteres. Recusa o orçamento aprovado, sem sessão marcada nem feita. O pedido fica `Desistido` |
| `POST /v1/orders/{id}/cancel` | `{ sessionId }`: cancela essa sessão; repetir responde 409. A devolução do sinal é combinada direto com o estúdio |
| `GET /v1/orders/{id}/move?sessionId=` | Dias e horários para onde a sessão confirmada pode ir |
| `POST /v1/orders/{id}/move` | `{ sessionId, startsAt }`. Vale até 48 horas antes; depois disso, só com o estúdio |

## Minha página

`GET /v1/studio/page` devolve `{ draft, published, publishedAt, savedAt }`. `PUT /v1/studio/page` salva o rascunho: `sections` (as sete, na ordem escolhida, cada uma com `visible`), `cover` (`texto`, `foto`, `dividida`), `font` (`gotica`, `classica`, `limpa`) e `colors` (`#rrggbb`). `POST /v1/studio/page/publish` põe o rascunho no ar.

`GET /v1/public/{slug}` passa a devolver também `minimumAge`, `faq`, `policies` (o sinal e as regras em frases, sem a chave Pix) e `page`, só com o que foi publicado.

## Flashes e galeria

| Rota | O que faz |
|---|---|
| `GET /v1/studio/showcase` | `{ flashes, gallery }` do estúdio |
| `POST /v1/studio/showcase` | `multipart/form-data`: `kind` (`flash` ou `gallery`) e `photo`. Flash: `name`, `price`, `sizeCm`, `status` (`Disponivel`, `Reservado`, `Vendido`). Galeria: `authorized=true`; a data e o texto da declaração ficam gravados com a foto |
| `PUT /v1/studio/showcase/{id}` | Muda um flash; a foto é opcional |
| `DELETE /v1/studio/showcase/{id}` | Remove o item e a imagem |
| `GET /v1/studio/showcase/{id}/photo` | A imagem, para o dono |
| `GET /v1/public/{slug}/showcase` | A mesma lista, para a página pública |
| `GET /v1/public/{slug}/showcase/{id}/photo` | A imagem, sem login (até 300 por minuto por IP) |

`GET /v1/public/{slug}` e `/showcase` também são lidas pelo servidor da página do nankora-web, para a busca e a prévia do link ([ADR 0032](../adr/0032-pagina-publica-no-servidor.md)). A foto da prévia (`og:image`) é a primeira da galeria ou, sem ela, o primeiro flash.

JPG ou PNG de até 5 MB; local e aparelho saem antes de guardar. Até 60 flashes e 30 fotos na galeria.

## Configurações

`GET /v1/studio/settings` devolve `{ slug, data }`, com o que foi respondido na liberação. `PUT /v1/studio/settings/{section}` salva um assunto por vez, com o mesmo corpo de `data`: `profile` (nome, seu nome, cidade, WhatsApp, Instagram, apresentação), `deposit` (Pix e sinal), `schedule` (dias e almoço) ou `rules` (intervalo, antecedência, prazo de resposta, idade mínima e políticas). Os campos dos outros assuntos são ignorados; o endereço e os preços não mudam por aqui. `409` se a página ainda não foi publicada. O WhatsApp aparece em `GET /v1/public/{slug}`.

`GET /bff/password?returnUrl=…`, com sessão, leva à troca de senha do Keycloak e volta. `GET /bff/user` passa a devolver o `email`.

## Preferências (ADR 0031)

`GET` e `PUT /v1/studio/preferences`, só o tatuador. O `PUT` manda o conjunto inteiro (`400` sem um dos dois campos) e devolve o mesmo corpo.

```json
{ "chatEnabled": true,
  "emails": { "newOrder": true, "proofSubmitted": true, "proofReminder": true, "changes": true, "agendaSummary": false } }
```

`GET /v1/public/{slug}` passa a devolver `chat`. Com `false`, a página não oferece o chat e `POST /v1/public/{slug}/chat` responde `404` com `type: "chat-off"`, menos para o próprio tatuador.

## Faturamento

`GET /v1/studio/billing?from=2027-01-01&to=2027-01-31`, só o tatuador. As duas datas entram, no fuso do estúdio, com no máximo dois anos entre elas. Devolve `{ from, to, total, groups: [{ status, sessions, value }], clients: [{ name, sessions, total, lastSession }] }`; `status` é `aguardando`, `confirmado` ou `realizado`. O valor de cada sessão é o orçamento aprovado dividido pelo número de sessões. Falta e sessão cancelada ou expirada não entram, e o e-mail do cliente não sai.

## Taxa do estúdio (ADR 0030)

Do tatuador, só do próprio estúdio. O cliente não vê, e nada é pago ou cobrado pelo Nankora. Datas como `2027-01-31`, no fuso do estúdio.

| Rota | O que faz |
|---|---|
| `GET /v1/studio/fee` | `{ enabled, place, model, value, cycle, dueDay, reminder, reminderDays }`. Quem nunca configurou recebe os campos nulos |
| `PUT /v1/studio/fee` | Grava o mesmo corpo. `model`: `day`, `month` ou `percent`; `cycle`: `week`, `fortnight` ou `month` (com `model` `month`, sempre `month`); `dueDay`: 0 (domingo) a 6 na semana e na quinzena, 1 a 31 no mês; `reminderDays`: 0 a 7. Com `enabled: false`, só desliga |
| `GET /v1/studio/fee/statement` | `{ fee, today, due, month: { from, realized, fee, keep }, charges }`. `month` é nulo com a taxa desligada. Cada cobrança traz `custom` (valor digitado) e `lateSessions` (sessões que entraram depois do pagamento) |
| `PUT /v1/studio/fee/charges/{chargeId}/amount` | `{ "amount": 150 }` substitui o valor calculado, em conta aberta ou paga. `amount` nulo volta ao cálculo (só em aberto) |
| `POST /v1/studio/fee/charges/{id}/pay` | `{ paidOn?, amount?, note?, days? }`; `days` só no modelo por dia. `204`; `409` se já paga |
| `DELETE /v1/studio/fee/charges/{id}/pay` | Desfaz |

Cada item de `charges`: `{ id, from, to, firstDay, lastDay, dueOn, place, model, value, sessions, sessionsValue, days, amount, paidOn, note }`. Períodos sem valor e sem pagamento não aparecem.

`GET /v1/studio/home` ganha `fee`, nulo com a taxa desligada: `{ place, today, due: charges, week: { model, value, days, amount, keep } }`, com as cobranças em aberto e a previsão sobre as sessões da semana. `week` é nulo na taxa fixa por mês.

## Dados e conta (ADR 0028)

| Rota | Quem | O que faz |
|---|---|---|
| `GET /v1/client/data` | Cliente com e-mail confirmado | `.zip` com `dados.json`, fotos e comprovantes, de todos os estúdios. |
| `POST /v1/client/data/erase` | Cliente | Corpo `{"confirm":"APAGAR"}`. `409` com sessão marcada ou comprovante em análise; `503` se a conta de login não saiu (repita). Responde `{"accountDeleted":true}`; `false` quando a conta cuida de um estúdio. |
| `GET /v1/studio/data` | Tatuador | `.zip` do estúdio e dos pedidos recebidos, sem o nome civil de quem usa nome social (nem o comprovante dessa pessoa). |
| `POST /v1/studio/data/delete` | Tatuador | Corpo `{"confirm":"<nome do estúdio>"}`. `409` com sessão confirmada no futuro. `204`; a página sai do ar e o endereço fica reservado. |

## Escrita com sessão

Todo método que não seja `GET`, `HEAD` ou `OPTIONS` manda o cabeçalho `X-CSRF`, com qualquer valor. Sem ele, `403`.

## Erros

`application/problem+json` (RFC 9457). Erro de campo vem em `errors`, com o nome do campo em camelCase.

```json
{
  "status": 400,
  "title": "One or more validation errors occurred.",
  "errors": { "displayName": ["Informe o nome, com até 120 caracteres, em uma linha."] }
}
```

O front trata pelo `status`: `401` sessão acabou, `403` sem acesso, `404` não existe, `409` conflito, `429` espere um pouco (limite das rotas públicas, sem corpo).

## Chat do cliente

`POST /v1/public/{slug}/chat`, com login (`401` sem sessão), atendido pelo Assistant. Com sessão, o `X-CSRF` é obrigatório. Na tela fica em `/pedir/{slug}/chat`, no endereço principal.

```json
{ "messages": [{ "role": "user", "content": "Quero um corvo no braço" }] }
```

De 1 a 30 mensagens, `role` `user` ou `assistant`, a última do cliente e com até 500 caracteres. Com `conversationId` (um UUID do navegador) a conversa é guardada por 30 dias. `captchaToken` é o token do Turnstile, exigido na primeira mensagem quando `GET /v1/public/{slug}/chat/config` devolve `captchaSiteKey`. A resposta é `text/event-stream`, um JSON por linha `data:`:

| `type` | Conteúdo |
|---|---|
| `text` | `text`: mais um pedaço da resposta |
| `summary` | `summary`: `{ idea, bodyPart, widthCm, heightCm, color, shading }` |
| `error` | `text`: aviso para mostrar; a conversa pode ser reenviada |
| `done` | Fim da resposta |

`400` para histórico inválido, `404` para estúdio não publicado, `403` sem o CAPTCHA, `429` acima de 10 mensagens por minuto por usuário e `503` sem o modelo ou acima do teto diário (neste caso com `type: "daily-limit"`) (200 por estúdio, 1000 no total).

`GET /v1/studio/assistant/conversations`, do tatuador: as 50 conversas mais recentes, `[{ id, updatedAt, turns: [{ role, content }], summary }]`.

## Entre serviços

O gateway não encaminha `/internal`. Cada serviço entra no Keycloak com o próprio cliente.

| Rota no Booking | Papel | Resposta |
|---|---|---|
| `GET /internal/v1/bookings/{bookingId}/contact?tenantId=` | `booking-internal` (Notification) | Contato para o e-mail, com `muted` (o que o tatuador desligou) |
| `GET /internal/v1/orders/{orderId}/contact?tenantId=` | `booking-internal` (Notification) | Contato para o e-mail |
| `GET /internal/v1/studios/by-slug/{slug}` | `studio-knowledge` | `{ tenantId, displayName, bodyParts, chat }` |
| `GET /internal/v1/studios/{tenantId}/agenda?date=` | `booking-internal` (Notification) | Sessões confirmadas do dia, para o resumo |
| `GET /internal/v1/studios/{tenantId}/knowledge` | `studio-knowledge` (Assistant) | `{ studioName, sections: [{ title, text }] }`; `404` se o estúdio não foi publicado. Sem chave Pix |
