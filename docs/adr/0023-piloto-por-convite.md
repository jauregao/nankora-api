# 0023. Piloto gratuito por convite

- **Status:** Aceito
- **Data:** 2026-12-28

## Contexto

O MVP 1 roda um piloto gratuito só com tatuadores escolhidos. A cobrança fica para o MVP 2. O cadastro no Keycloak é aberto (ADR 0017).

## Decisão

- O cadastro continua aberto. O convite é conferido pelo Booking na criação do estúdio, com o e-mail já confirmado.
- `pilot_access` guarda o e-mail em minúsculas e a situação (`Pending`, `Approved`, `Revoked`). Quem tenta sem convite fica pendente e recebe `403` com `type: "pilot_closed"`.
- Revogar grava `tenants.suspended_at`: o painel fecha, a página pública responde `404` e nada é apagado.
- A administração usa o papel `admin`, dado à mão no console do Keycloak, e vê só contagens, nunca os clientes de um tatuador.

## Consequências

- Nenhuma extensão no Keycloak para manter.
- Fica conta no Keycloak de quem não entrou, e o e-mail dela em `pilot_access`.
- Links de comprovante já enviados continuam valendo depois de uma revogação.
- O usuário `admin` precisa de segundo fator antes de o sistema ir ao ar.
