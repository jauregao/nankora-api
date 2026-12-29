# 0008. Keycloak e BFF

- **Status:** Aceito
- **Data:** 2026-12-27

## Contexto

O tatuador faz login; o cliente não tem conta.

## Decisão

Keycloak com OIDC e PKCE. O gateway é o BFF: cookie `HttpOnly` e proteção CSRF, sem token no Angular. O cliente usa link mágico assinado, com expiração, válido para uma reserva. Cada serviço valida o JWT. (O link mágico saiu: ver ADR 0026.)

## Consequências

- Keycloak fora do ar só impede o login.
- Os serviços guardam em cache as chaves de validação.
