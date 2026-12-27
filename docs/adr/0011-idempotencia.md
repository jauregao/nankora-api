# 0011. Idempotência

- **Status:** Aceito
- **Data:** 2026-12-27

## Contexto

Cliques duplos, reenvios e entrega repetida de mensagens são esperados.

## Decisão

`Idempotency-Key` guardada no PostgreSQL por 24h para reservar, enviar comprovante, aprovar e recusar. Inbox do Wolverine nos consumidores, por `eventId`.

## Consequências

- Repetir a requisição devolve o mesmo resultado.
- Um e-mail ainda pode sair duas vezes se o processo cair entre o envio e o registro no inbox. Usar o `eventId` como chave de idempotência no provedor, se ele aceitar.
