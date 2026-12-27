# 0005. Versionamento de eventos e APIs

- **Status:** Aceito
- **Data:** 2026-12-27

## Contexto

Produtor e consumidor são publicados separadamente.

## Decisão

Eventos em JSON que só ganham campos opcionais; mudança incompatível vira evento `V2`. APIs com `/v1`. No CI, os eventos são validados contra os schemas e exemplos. Sem Schema Registry e sem PactNet.

## Consequências

- Menos um componente na VPS.
- A compatibilidade depende dos testes, não do broker.
- Um evento e sua versão `V2` convivem até o consumidor migrar.
