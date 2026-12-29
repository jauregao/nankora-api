# Contratos de eventos

## Objetivo

Definir os eventos que o Booking publica e o Notification e o Assistant consomem, para evoluírem sem quebrar uns aos outros.

> **Estado atual:** Todos os eventos são publicados pelo Booking. Os de reserva vão para o Notification; o do estúdio, para o Assistant.

## Tecnologias

Apache Kafka 4.4, JSON e JSON Schema. Wolverine cuida de outbox, inbox, retry e dead-letter.

## Como executar

Para subir o Kafka local, na raiz do repositório (com o `.env` preenchido):

```powershell
docker compose up -d kafka kafka-topics
```

Os testes validam os exemplos contra os schemas, e o evento publicado de verdade contra o schema dele:

```powershell
dotnet test --solution Nankora.slnx
```

## Arquitetura

```mermaid
flowchart LR
    booking[Booking] --> outbox[(outbox)]
    outbox --> topic[[booking.events<br/>chave bookingId]]
    topic --> notification[Notification]
    notification --> inbox[(inbox)]
    notification -- consulta contato --> booking
    outbox --> studio[[studio.events<br/>chave tenantId]]
    studio --> assistant[Assistant]
    assistant -- consulta conteúdo --> booking
    notification --> email[Provedor de e-mail]
```

## Principais decisões

- [Kafka com Wolverine](../adr/0004-kafka-e-wolverine.md)
- [Versionamento de eventos e APIs](../adr/0005-versionamento-de-contratos.md)
- [Dados pessoais fora dos eventos](../adr/0014-dados-pessoais-fora-dos-eventos.md)

## Tópico

| Item | Valor |
|---|---|
| Tópico | `booking.events` |
| Produtor | Booking |
| Consumidor | Notification |
| Chave | `bookingId` |
| Partições | 3 |
| Retenção | 7 dias (proposta) |
| Formato | JSON, UTF-8, campos em camelCase |

## Tópico `studio.events`

| Evento | Quando | Consumidor |
|---|---|---|
| [`StudioKnowledgeChanged`](schemas/StudioKnowledgeChanged.schema.json) ([exemplo](examples/StudioKnowledgeChanged.json)) | Estúdio publicado, ou perfil ou tabela de preços alterados. | Assistant: busca o conteúdo pela API e reindexa. |
| [`StudioDeleted`](schemas/StudioDeleted.schema.json) ([exemplo](examples/StudioDeleted.json)) | O tatuador excluiu o estúdio. | Assistant: apaga a base de conhecimento e as conversas. |

Mesmas partições e retenção. A chave é o `tenantId`, e o evento não tem `bookingId` nem conteúdo.

## Campos comuns (todos obrigatórios)

| Campo | Tipo | Uso |
|---|---|---|
| `eventId` | UUID | Identifica o evento; o inbox descarta repetidos |
| `type` | texto | Nome do evento |
| `occurredAt` | data e hora UTC | Quando o fato aconteceu |
| `tenantId` | UUID | Tatuador dono da reserva |
| `bookingId` | UUID | Reserva; também é a chave |

O contexto de trace vai no cabeçalho `traceparent` (W3C), fora do corpo.

## Eventos

| Evento | Quando | Campos próprios | E-mail |
|---|---|---|---|
| [`ProofSubmitted`](schemas/ProofSubmitted.schema.json) ([exemplo](examples/ProofSubmitted.json)) | Horário marcado com comprovante, ou comprovante reenviado; reserva em EmAnalise. | `attempt` | Tatuador: link para validar no painel. |
| [`ProofReviewReminderDue`](schemas/ProofReviewReminderDue.schema.json) ([exemplo](examples/ProofReviewReminderDue.json)) | Reserva parada em EmAnalise além do prazo de lembrete. | `waitingSince`, `reminderNumber` | Tatuador: lembrete. |
| [`ProofRejected`](schemas/ProofRejected.schema.json) ([exemplo](examples/ProofRejected.json)) | Tatuador recusou o comprovante; reserva em Recusada. | `reasonCode` (hoje sempre `other`), `resubmitUntil` | Cliente: aviso e novo prazo; o motivo fica no pedido. |
| [`BookingConfirmed`](schemas/BookingConfirmed.schema.json) ([exemplo](examples/BookingConfirmed.json)) | Tatuador aprovou; reserva em Confirmada. | `startsAt`, `endsAt`, `timeZone` | Cliente: confirmação. |
| [`BookingExpired`](schemas/BookingExpired.schema.json) ([exemplo](examples/BookingExpired.json)) | Prazo de envio venceu; o horário é liberado. | `previousStatus` | Cliente: aviso de expiração. |
| [`StudioFeeReminderDue`](schemas/StudioFeeReminderDue.schema.json) ([exemplo](examples/StudioFeeReminderDue.json)) | A taxa do estúdio vence em N dias (`kind` `before`) ou hoje (`due`); ADR 0030. Chave de partição: `chargeId`; sem `bookingId`. | `chargeId`, `kind` | Tatuador: lembrete, se ainda não marcou como pago. |
| [`OrderChanged`](schemas/OrderChanged.schema.json) ([exemplo](examples/OrderChanged.json)) | Pedido criado, respondido ou vencido, e mudanças na agenda dele (ADRs 0024 e 0027). Chave de partição: `orderId`. | `orderId`, `change` | Cliente e tatuador: conforme a mudança. |
| [`DailyAgendaDue`](schemas/DailyAgendaDue.schema.json) ([exemplo](examples/DailyAgendaDue.json)) | De manhã, para quem ligou o resumo e tem sessão confirmada no dia (ADR 0031). Chave de partição: `tenantId`; não tem `bookingId`. | `date` | Tatuador: a agenda do dia. |

`ProofReviewReminderDue` não estava na lista aprovada: ver [ADR 0015](../adr/0015-recusa-e-lembretes.md).

## Regras

1. O evento não leva nome, e-mail, telefone, arquivo nem link mágico ([ADR 0014](../adr/0014-dados-pessoais-fora-dos-eventos.md)).
2. A publicação sai do outbox, na mesma transação que muda a reserva.
3. A entrega é pelo menos uma vez. O consumidor precisa tolerar repetição.
4. A ordem só é garantida entre eventos da mesma reserva.
5. Só se acrescentam campos opcionais. Remover, renomear, mudar tipo ou significado cria um evento `V2`.
6. O consumidor ignora campos que não conhece.
7. Os schemas permitem campos extras por causa da regra 6.

## Testes de contrato

No CI, o produtor valida o que serializa contra o schema, e o consumidor processa o exemplo.
