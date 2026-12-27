# 0004. Kafka com Wolverine

- **Status:** Aceito
- **Data:** 2026-12-27

## Contexto

E-mails podem esperar, e a reserva não pode falhar porque a mensageria caiu. MassTransit v9 passou a ser comercial.

## Decisão

Kafka em um único nó, no Docker Compose, com Wolverine: outbox no produtor, inbox no consumidor, retry e dead-letter. Um tópico por produtor, chave `bookingId`, 3 partições.

## Consequências

- Kafka fora do ar só atrasa os e-mails.
- Alerta se um evento ficar parado no outbox por mais de 2 minutos e na primeira mensagem em dead-letter.
- Reprocessamento manual, com runbook.
- Kafka pesa na memória da VPS.
