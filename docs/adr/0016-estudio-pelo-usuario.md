# 0016. O estúdio vem do usuário, não do token

- **Status:** Aceito
- **Data:** 2026-12-28

## Contexto

O tenant vinha de um atributo `tenant_id` gravado à mão em cada usuário do Keycloak. Com cadastro aberto, ninguém grava esse atributo, e o cliente também terá conta.

## Decisão

O Booking guarda o vínculo entre a claim `sub` e o estúdio em `studio_members`, sem RLS, como `tenants`. A política de tatuador exige o papel `tatuador`; o estúdio é procurado a cada requisição. O front pergunta `GET /v1/studio/me`.

## Consequências

- O cadastro (etapa 1) cria o estúdio e o vínculo no próprio Booking, sem escrever no Keycloak.
- Uma consulta a mais por requisição autenticada, pela chave primária.
- Um usuário cuida de um estúdio só.
