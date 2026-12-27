# Contratos de eventos

## Tópico

| Item | Valor |
|---|---|
| Tópico | `booking.events` |
| Produtor | API (módulo Booking) |
| Consumidor | Notification |
| Chave | `bookingId` |
| Partições | 3 |
| Retenção | 7 dias (proposta) |
| Formato | JSON, UTF-8, campos em camelCase |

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
| [`BookingRequested`](schemas/BookingRequested.schema.json) ([exemplo](examples/BookingRequested.json)) | Reserva criada em AguardandoComprovante. | `startsAt`, `endsAt`, `timeZone`, `proofDeadline` | Cliente: link para enviar o comprovante. |
| [`ProofSubmitted`](schemas/ProofSubmitted.schema.json) ([exemplo](examples/ProofSubmitted.json)) | Comprovante enviado; reserva em EmAnalise. | `attempt` | Tatuador: link para validar no painel. |
| [`ProofReviewReminderDue`](schemas/ProofReviewReminderDue.schema.json) ([exemplo](examples/ProofReviewReminderDue.json)) | Reserva parada em EmAnalise além do prazo de lembrete. | `waitingSince`, `reminderNumber` | Tatuador: lembrete. |
| [`ProofRejected`](schemas/ProofRejected.schema.json) ([exemplo](examples/ProofRejected.json)) | Tatuador recusou o comprovante; reserva em Recusada. | `reasonCode`, `resubmitUntil` | Cliente: motivo e novo prazo. |
| [`BookingConfirmed`](schemas/BookingConfirmed.schema.json) ([exemplo](examples/BookingConfirmed.json)) | Tatuador aprovou; reserva em Confirmada. | `startsAt`, `endsAt`, `timeZone` | Cliente: confirmação. |
| [`BookingExpired`](schemas/BookingExpired.schema.json) ([exemplo](examples/BookingExpired.json)) | Prazo de envio venceu; o horário é liberado. | `previousStatus` | Cliente: aviso de expiração. |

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
