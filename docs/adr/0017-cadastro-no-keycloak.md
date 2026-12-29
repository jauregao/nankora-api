# 0017. Cadastro e senha ficam no Keycloak

- **Status:** Aceito; o grupo `tatuadores` foi substituído pelo ADR 0025
- **Data:** 2026-12-28

## Contexto

O tatuador precisa criar a conta sozinho, confirmar o e-mail e recuperar a senha. O Keycloak já faz isso; a alternativa era um formulário próprio falando com a API de administração.

## Decisão

Cadastro aberto no realm, com e-mail como usuário, confirmação obrigatória e tema com as cores da marca. O gateway abre o cadastro com `prompt=create`. Todo cadastro entra no grupo `tatuadores`, que dá o papel `tatuador`. O estúdio é criado pelo Booking no primeiro acesso (`PUT /v1/studio/me`), com endereço provisório, e nunca é ligado a um estúdio existente pelo e-mail.

## Consequências

- Nenhuma senha passa pelo nosso código.
- As telas são as do desenho: o tema `nankora` tem páginas próprias (`nk.ftl` e um `.ftl` por tela) em vez do leiaute do Keycloak. A cada atualização do Keycloak, conferir se os campos que o servidor espera mudaram.
- A senha e o aceite dos termos são pedidos no próprio cadastro (fluxo `cadastro` do realm, decidido em 2026-12-29). Para a senha, ligamos `always_set_password_on_register_form`, que o Keycloak marca como obsoleto: se sumir, a senha volta a ser pedida depois da confirmação do e-mail. A conta continua sem sessão até o e-mail ser confirmado.
- O e-mail de confirmação tem um link "Confirmar" (tema de e-mail `nankora`).
- Na etapa 4 a conta de cliente não pode cair no grupo `tatuadores`: o cadastro dela precisa de outro caminho.
- Login com Google só aparece com a credencial no `.env` e `GOOGLE_LOGIN_ENABLED=true`.
