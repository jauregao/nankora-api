# 0015. Horário durante a recusa e lembretes

- **Status:** Aceito
- **Data:** 2026-12-27

## Contexto

Falta definir se o horário continua bloqueado depois de uma recusa. E o lembrete ao tatuador não tinha um evento que o disparasse.

## Decisão

Em Recusada o horário continua bloqueado até `resubmitUntil`. O Booking agenda os lembretes e publica `ProofReviewReminderDue`.

## Consequências

- O cliente não perde a vaga por ter enviado o arquivo errado.
- O horário pode ficar preso por mais tempo.
- Intervalo dos lembretes e prazo de reenvio são configuráveis. Valores iniciais, a confirmar com tatuadores: lembrete a cada 4 horas, no máximo 3, e 24 horas para reenviar.
