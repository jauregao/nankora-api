# 0006. Agenda sem double booking

- **Status:** Aceito
- **Data:** 2026-12-27

## Contexto

Dois clientes podem tentar o mesmo horário ao mesmo tempo.

## Decisão

Exclusion constraint do PostgreSQL (`btree_gist`) sobre tenant e intervalo `tstzrange`, aplicada às reservas que ocupam o horário. Datas em UTC.

## Consequências

- A garantia fica no banco, mesmo com mais de uma réplica do serviço Booking.
- O conflito vira erro tratado, respondido como horário indisponível.
- Os buffers precisam entrar no intervalo gravado: o intervalo entre sessões vai em `blocked_until` (ADR 0026).
