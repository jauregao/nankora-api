# 0012. Sem Redis e PgBouncer por enquanto

- **Status:** Aceito
- **Data:** 2026-12-27

## Contexto

Carga de projeto: 50 tatuadores, 500 reservas por mês, picos de 20 requisições por segundo.

## Decisão

Só adicionar cache distribuído ou pool externo se o teste de carga com k6 mostrar a necessidade. Rate limit na memória do gateway; limites de armazenamento e de tokens de LLM por tenant.

## Consequências

- Menos componentes para operar.
- Se o gateway ganhar réplicas, o rate limit passa a ser aproximado.
