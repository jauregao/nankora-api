# 0020. Base de conhecimento do assistente

- **Status:** Proposto
- **Data:** 2026-12-28

## Contexto

O assistente responde com o que cada estúdio informou. O conteúdo é do Booking, e o Assistant tem banco próprio. O texto vai para um modelo externo, e um estúdio nunca pode ver o de outro.

## Decisão

- O Booking publica `StudioKnowledgeChanged` pelo outbox, só com o `tenantId`, no tópico `studio.events`.
- O Assistant busca o conteúdo em `GET /internal/v1/studios/{tenantId}/knowledge`, com um cliente próprio no Keycloak e o papel `studio-knowledge`, que não lê contato de cliente.
- O Booking decide o que sai: chave Pix e nome do recebedor nunca, e telefone, e-mail ou documento escritos em campo livre são apagados.
- Cada seção do formulário vira um trecho, com até 800 caracteres.
- Os vetores são do `gemini-embedding-2`, com 768 dimensões, no pgvector. Trecho que não mudou não gera vetor de novo.
- A tabela tem Row-Level Security forçado. A busca é exata, sem índice aproximado.
- Estúdio sem índice é indexado na primeira busca, o que cobre os publicados antes.

## Consequências

- A indexação atrasa alguns segundos em relação à mudança.
- Trocar o modelo ou a dimensão exige reindexar tudo.
- Com o modelo fora do ar ou a cota estourada, o evento tenta de novo e vai para a dead-letter.
- Se um estúdio passar a ter milhares de trechos, entra um índice HNSW.
- A limpeza de dado pessoal é por formato: um nome escrito em campo livre passa.
