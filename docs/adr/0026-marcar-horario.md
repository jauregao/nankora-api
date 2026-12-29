# 0026. O horário é marcado no pedido aprovado, com o comprovante junto

- **Status:** Aceito
- **Data:** 2026-12-28

## Contexto

O pedido é aprovado antes de haver horário (ADR 0024) e o cliente tem conta (ADR 0025). Faltava marcar a sessão. A reserva direta pela página pública e o link mágico para o comprovante deixaram de ter função.

## Decisão

- Só um pedido `Aprovado` marca horário, e só o dono dele, com login. Ele tem 7 dias; depois o pedido vira `Vencido`.
- Os horários livres saem da agenda do formulário de liberação, no fuso do estúdio: dias e horas de atendimento, almoço, intervalo entre sessões e antecedência. Começam de 30 em 30 minutos, até 90 dias à frente, e precisam caber a duração que o tatuador deu.
- A escolha do horário e o comprovante do sinal vão no mesmo envio. A reserva já nasce em `EmAnalise`: não há horário segurado sem comprovante.
- O intervalo entre sessões entra em `blocked_until`, e a exclusion constraint passa a valer sobre `starts_at`–`blocked_until` (ADR 0006).
- Cada pedido tem no máximo uma reserva viva (índice único em `order_id`).
- Na recusa, o horário segue bloqueado até o fim do prazo de reenvio (ADR 0015). O tatuador escreve o que está errado, o texto fica na reserva e não vai no evento nem no e-mail (ADR 0014). Sem reenvio no prazo, a reserva expira e o pedido volta a `Aprovado`.
- `POST /v1/public/{slug}/bookings`, `/v1/public/proof`, o link mágico e o evento `BookingRequested` saem.

## Consequências

- Dois clientes podem escolher o mesmo horário na tela; o banco aceita um, e o outro recebe `409` e escolhe de novo.
- O comprovante precisa estar pronto antes de o horário ser garantido.
- O prazo de 7 dias é fixo. `Bookings:ProofDeadline` deixou de existir.
- Reservas anteriores ficam sem pedido (`order_id` nulo) e seguem visíveis no painel.
- A agenda é lida do rascunho publicado; ainda não há tela para o tatuador mudá-la depois.
