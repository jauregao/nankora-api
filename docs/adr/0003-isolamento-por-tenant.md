# 0003. Isolamento por tenant

- **Status:** Aceito
- **Data:** 2026-12-27

## Contexto

Um tatuador nunca pode ver dados de outro.

## Decisão

`tenantId` em todas as tabelas e Row-Level Security com `FORCE`. A aplicação não é dona das tabelas e define o tenant por transação com `set_config(..., true)`. O tenant vem do token ou do slug, nunca do corpo.

## Consequências

- Um `WHERE` esquecido não vaza dados.
- Todo acesso ao banco precisa de transação com o tenant definido, inclusive consumidores e tarefas agendadas.
- Testes usam dois tenants.
