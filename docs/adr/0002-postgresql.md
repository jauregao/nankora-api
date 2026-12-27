# 0002. PostgreSQL como banco

- **Status:** Aceito
- **Data:** 2026-12-27

## Contexto

O banco precisa impedir double booking, isolar os tenants e guardar os vetores do RAG, num ambiente simples de operar.

## Decisão

PostgreSQL no lugar do SQL Server, em uma única instância, com um banco por serviço. Exclusion constraint para a agenda, Row-Level Security para os tenants e pgvector para o RAG.

## Consequências

- Agenda, isolamento e RAG usam o mesmo banco, sem outra peça para operar.
- Se a instância cair, orçamento e reserva param.
