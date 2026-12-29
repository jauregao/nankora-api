# 0031. Preferências de e-mail e chat desligável

- **Status:** Proposto
- **Data:** 2026-12-29

## Contexto

O quadro D2 tem um cartão de notificações e um interruptor para o chat do assistente. O Notification manda todos os e-mails a todos os tatuadores, e a página sempre oferece o chat.

## Decisão

- As preferências são do estúdio e ficam na própria linha dele, em `tenants`: `chat_enabled` e `email_choices` (JSON). Sem valor gravado, vale o padrão: chat e e-mails ligados, resumo da agenda desligado.
- O Booking não deixa de publicar evento. A resposta da rota interna de contato leva `muted`, a lista do que o tatuador desligou, e o **Notification** decide não mandar.

| Interruptor | E-mails do tatuador |
|---|---|
| Pedido novo (`newOrder`) | `OrderChanged` `submitted` |
| Comprovante enviado (`proofSubmitted`) | `ProofSubmitted` |
| Lembrar de conferir comprovante (`proofReminder`) | `ProofReviewReminderDue` |
| Remarcação ou cancelamento (`changes`) | `reschedule_accepted`, `reschedule_declined`, `client_canceled`, `client_rescheduled` |
| Resumo da agenda de manhã (`agendaSummary`) | `DailyAgendaDue` |

- Sempre saem: os e-mails de conta e segurança (são do Keycloak), a resposta do cliente a uma pergunta (`answered`), o orçamento recusado pelo cliente (`declined`) e tudo o que vai para o cliente.
- **Resumo da agenda:** a tarefa agendada do Booking publica `DailyAgendaDue`, sem dado pessoal, uma vez por dia, entre as 7h (`Notifications:AgendaSummaryHour`) e o meio-dia no fuso do estúdio, só quando há sessão confirmada. O Notification busca os horários e nomes em `/internal/v1/studios/{tenantId}/agenda`.
- **Chat desligado:** a página pública não mostra os links do chat, a tela do chat leva ao formulário e o Assistant responde `404` com `type: "chat-off"`. O próprio tatuador continua testando o assistente no painel.

## Consequências

- Desligar vale para os eventos ainda não entregues.
- O Assistant consulta o Booking para saber se quem chama é o dono, só quando o chat está desligado.
- As preferências não são dado pessoal; saem na exportação do estúdio e voltam ao padrão na exclusão (ADR 0028).

## Alternativa

O Notification guardar as preferências no próprio banco, alimentado por evento: tira uma informação da consulta, mas duplica o dado e cria uma ordem entre eventos para cuidar.
