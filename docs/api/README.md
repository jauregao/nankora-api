# Contrato da API

Combinado antes de cada etapa, para o front e o back andarem em paralelo. O navegador fala só com o gateway.

## Sessão

| Rota | Para quê |
|---|---|
| `GET /bff/login?returnUrl=/caminho` | Abre o login; volta para um caminho do próprio site |
| `GET /bff/user` | `200` com quem está logado, `401` sem sessão |
| `GET <logoutUrl>` | Sai, usando o `logoutUrl` de `/bff/user` |

```json
{ "name": "ana", "roles": ["tatuador"], "logoutUrl": "/bff/logout?sid=..." }
```

Papéis: `tatuador` e `cliente`. O estúdio não vem no token.

## Estúdio do tatuador

`GET /v1/studio/me`: `200` para tatuador com estúdio, `401` sem sessão, `403` sem o papel ou sem estúdio.

```json
{ "slug": "ana", "displayName": "Ana Tattoo" }
```

## Escrita com sessão

Todo método que não seja `GET`, `HEAD` ou `OPTIONS` manda o cabeçalho `X-CSRF`, com qualquer valor. Sem ele, `403`.

## Erros

`application/problem+json` (RFC 9457). Erro de campo vem em `errors`, com o nome do campo em camelCase.

```json
{
  "status": 400,
  "title": "One or more validation errors occurred.",
  "errors": { "displayName": ["Informe o nome, com até 120 caracteres, em uma linha."] }
}
```

O front trata pelo `status`: `401` sessão acabou, `403` sem acesso, `404` não existe, `409` conflito, `429` espere um pouco (limite das rotas públicas, sem corpo).
