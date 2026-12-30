# 0035. Prazo de conferência do comprovante

- **Status:** Proposto
- **Data:** 2026-12-30

## Contexto

Quem manda o comprovante fica em `EmAnalise` até o estúdio conferir. O ADR 0015 previa três lembretes, um a cada 4 horas, e depois disso nada: um comprovante esquecido segurava o horário sem ninguém ser avisado de novo.

## Decisão

- O estúdio tem 72 horas para conferir (`Bookings:ReviewWindow`). Se a sessão vier antes, o prazo acaba um dia antes dela.
- Vencido o prazo, **nada é liberado nem confirmado sozinho**: o cliente pode ter pago, e só o estúdio sabe.
- Os três primeiros lembretes continuam. Depois do prazo, o tatuador recebe um por dia, até responder ou a sessão começar.

## Consequências

- Ninguém perde o horário nem o sinal por demora do estúdio.
- O horário pode ficar preso até a data da sessão, se o estúdio não responder.
- O cliente não é avisado do atraso; a tela continua em "Em análise".
