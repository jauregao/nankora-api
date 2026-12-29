# 0017. Cadastro e senha ficam no Keycloak

- **Status:** Aceito; o grupo `tatuadores` foi substituído pelo ADR 0025
- **Data:** 2026-12-28

## Contexto

O tatuador precisa criar a conta sozinho, confirmar o e-mail e recuperar a senha. O Keycloak já faz isso; a alternativa era um formulário próprio falando com a API de administração.

## Decisão

Cadastro aberto no realm, com e-mail como usuário, confirmação obrigatória e tema com as cores da marca. O gateway abre o cadastro com `prompt=create`. Todo cadastro entra no grupo `tatuadores`, que dá o papel `tatuador`. O estúdio é criado pelo Booking no primeiro acesso (`PUT /v1/studio/me`), com endereço provisório, e nunca é ligado a um estúdio existente pelo e-mail.

## Consequências

- Nenhuma senha passa pelo nosso código.
- No Keycloak 26.8 a senha é pedida depois de confirmar o e-mail, e não no formulário como no desenho. O tema muda as cores, não o leiaute, e o aceite dos termos é um aviso na página do app.
- Na etapa 4 a conta de cliente não pode cair no grupo `tatuadores`: o cadastro dela precisa de outro caminho.
- Login com Google fica desligado até existir a credencial no `.env`.
