# 0002. PostgreSQL como banco

- **Status:** Aceito
- **Data:** 2026-12-27

## Contexto

O banco precisa servir agora a um ambiente simples e, na fase extra, a um laboratório de replicação leader-based.

## Decisão

PostgreSQL no lugar do SQL Server, em uma única instância, com um banco por serviço. pgvector para o RAG. Na fase extra, CloudNativePG com 1 líder e 2 réplicas no k3d.

## Consequências

- A replicação fica para depois do case pronto.
- Se a instância cair, orçamento e reserva param.
- A mudança para réplicas vai exigir separar leituras que toleram atraso.
