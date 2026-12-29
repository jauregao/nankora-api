# 0032. Página do tatuador montada no servidor

- **Status:** Proposto
- **Data:** 2026-12-29

## Contexto

A página em `<slug>.<domínio>` é o link que o tatuador divulga. Montada só no navegador, a busca e a prévia de link dos mensageiros recebem um HTML vazio, sem título, descrição ou imagem.

## Decisão

- O nankora-web usa o Angular SSR e monta no servidor só a raiz (`/`): a página do tatuador e a home. O resto continua só no navegador.
- O servidor lê apenas as rotas públicas (`GET /v1/public/{slug}` e `/showcase`), em `API_URL`, sem repassar cookie. A resposta segue junto com a página, e o navegador não busca de novo.
- Título e descrição saem do que o estúdio publicou; a imagem é a primeira foto da galeria ou, sem ela, o primeiro flash. Estúdio que não existe responde 404.
- Só os hosts de `security.allowedHosts` são atendidos.

## Consequências

- O front passa a ter um processo Node em produção, além dos arquivos estáticos.
- `API_URL` em produção é o endereço interno do Booking. Pelo gateway, o limite de 30 requisições por minuto por IP seria dividido por todas as visitas.
- O proxy da frente separa `/v1`, `/bff` e o retorno do login (gateway) do resto (servidor da página).
- Sem cache no servidor: cada visita lê a API. Se pesar, entra um cache curto por estúdio.

## Alternativas

- Gerar as páginas no build: estúdios são criados e publicados depois do build.
- O gateway inserir as metatags no `index.html`: resolve a prévia, mas não o conteúdo para a busca, e põe HTML no gateway.
