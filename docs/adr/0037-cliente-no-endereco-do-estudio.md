# 0037. Cliente no endereço do estúdio

- **Status:** Aceito
- **Data:** 2026-12-30

## Contexto

Cliente e tatuador dividiam a mesma entrada e o mesmo cabeçalho no endereço principal (ADR 0025): quem entrava sem destino caía no painel, mesmo sem estúdio. E o cliente saía da página do tatuador para pedir.

## Decisão

- A conta continua uma só. Quem separa os dados é o vínculo com o estúdio, como antes.
- O cliente pede, conversa e acompanha em `<slug>.<domínio>`, vendo só os pedidos daquele estúdio. O endereço principal continua listando todos.
- O tatuador entra por `/tatuador`, no endereço principal.
- Login, cadastro, senha e saída passam pelo endereço principal, o único cadastrado no Keycloak (ele não aceita curinga de subdomínio). O `returnUrl` aceita um caminho, o site principal ou a página de um estúdio, com o mesmo protocolo e porta.
- O cookie da sessão vale para o domínio e os subdomínios (`App:Domain`). O da administração continua preso ao endereço.
- Em desenvolvimento o domínio é `nankora.localhost`: o navegador não compartilha cookie entre `localhost` e seus subdomínios.

## Consequências

- Entrar ou sair em um endereço vale para todos.
- Qualquer serviço publicado num subdomínio recebe o cookie da sessão, inclusive o Keycloak em `auth.`: o limite de cabeçalho dele precisa subir, e um subdomínio para código de terceiros não pode existir.
- O rascunho guardado no navegador (ADR 0025) passa a ser por endereço de estúdio.

Substitui, do 0025, o pedido e o login no endereço principal e a sessão presa a ele.

## Alternativas

- Uma conta por estúdio: o cliente teria um cadastro para cada tatuador e não veria os pedidos juntos.
- Só separar o visual, sem mudar o endereço: menos trabalho, mas o cliente continuaria saindo da página do tatuador.
