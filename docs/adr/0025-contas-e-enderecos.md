# 0025. Uma conta para cliente e tatuador

- **Status:** Aceito (endereço do cliente e sessão substituídos pelo 0037)
- **Data:** 2026-12-28

## Contexto

O cliente passa a ter conta para pedir orçamento e conversar. Até aqui todo cadastro entrava no grupo `tatuadores` (ADR 0017), e o painel criava o estúdio sozinho no primeiro acesso (ADR 0016). Além disso, a sessão do gateway é do endereço principal, e a página do estúdio mora em `<slug>.`.

## Decisão

- O realm não tem grupo nem papel padrão. Tatuador é quem tem vínculo em `studio_members`; o Booking só exige sessão e procura o estúdio em cada rota. O papel `admin` continua.
- O estúdio nasce no botão "Criar meu estúdio", com o convite do piloto conferido ali (ADR 0023). A mesma conta pode ser cliente e tatuador.
- Pedido, chat e login ficam no endereço principal (`/pedir/<slug>`, `/pedir/<slug>/chat`). A página do estúdio só leva até lá.
- O chat exige login no Assistant e no gateway, que limita por usuário.
- O que a pessoa digitou fica no `localStorage` por até 24 horas para voltar depois do login. O `sessionStorage` não serve: o link de confirmação do cadastro abre em outra aba.

## Consequências

- Uma sessão só, sem cookie compartilhado entre subdomínios nem retorno de cada slug registrado no Keycloak.
- Toda rota nova do painel precisa procurar o estúdio de quem chama: a política de autorização já não garante isso.
- O rascunho fica no navegador, inclusive em computador compartilhado, até ser usado ou vencer.
- Realms já importados continuam com o grupo padrão até serem recriados; o papel que ele dá não é mais lido.
