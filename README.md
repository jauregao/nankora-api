# nankora-api

Back-end da Nankora. O front-end fica no repositório [nankora-web](https://github.com/jauregao/nankora-web).

> **Estado atual:** a fundação, o orçamento e o formulário de liberação estão prontos: o tatuador novo preenche o estúdio, para quando quiser, e a página só vai ao ar no envio. O cliente vê a página pública do tatuador, recebe a faixa de preço e manda um pedido com fotos pela própria conta; o tatuador aprova o valor, pergunta ou recusa (ADR 0024). No pedido aprovado, o cliente escolhe um dos horários livres e manda o comprovante do sinal no mesmo envio (ADR 0026). A agenda recusa horários sobrepostos e o reenvio com `Idempotency-Key` não duplica a reserva. O tatuador confirma ou recusa, e o cliente é avisado; recusado, ele pode mandar outro. Sem resposta, o tatuador recebe 3 lembretes, um a cada 4 horas e, passadas 72 horas, um por dia até a sessão; o horário não é liberado sozinho (ADR 0035). O Booking publica os eventos pelo outbox e o Notification envia os e-mails. Orçamento, envio do comprovante, validação e preços têm tela no nankora-web. O assistente já indexa o que cada estúdio publicou e busca os trechos de um estúdio por vez; o cliente, com conta, conversa com ele em `/pedir/<slug>/chat`, e a conversa termina num resumo da ideia, que preenche o pedido. No painel, o tatuador vê o dia e o calendário, remarca, cancela, conclui, bloqueia horários, divide um projeto em várias sessões (ADR 0027). Cliente e tatuador baixam os próprios dados e podem apagá-los, e os prazos de guarda são aplicados uma vez por dia (ADR 0028). Quem paga taxa a um estúdio pode anotá-la (por dia, por mês ou porcentagem), ver o que está a pagar e receber um lembrete por e-mail; o Nankora só faz a conta (ADR 0030, proposto). Nas configurações, o tatuador escolhe quais e-mails recebe, inclusive um resumo da agenda de manhã, e pode desligar o chat (ADR 0031). O piloto do MVP 1 é por convite: só e-mail liberado pela administração cria estúdio (ADR 0023). A área admin tem login próprio com segundo fator, visão geral, tatuadores (suspender e reativar), sistema e auditoria (ADR 0033); a cobrança fica para o MVP 2 (ADR 0034). O diagrama abaixo é a arquitetura alvo.

A página do tatuador (`<slug>.<domínio>`) é montada no servidor do nankora-web, para aparecer na busca e na prévia de link ([ADR 0032](docs/adr/0032-pagina-publica-no-servidor.md), proposto).

## Objetivo

Plataforma multi-tenant de orçamento e agenda para tatuadores: o cliente pede um orçamento, o tatuador aprova, o cliente marca o horário com o comprovante do sinal e o tatuador confere no painel. A plataforma não processa o pagamento do cliente, e a assinatura do tatuador ainda não é cobrada.

É principalmente um projeto de estudo, para praticar microsserviços, mensageria, observabilidade, multi-tenancy, concorrência, segurança e IA com RAG.

## Serviços

| Projeto | Papel | Porta local |
|---|---|---|
| `src/Nankora.Gateway` | Gateway e BFF | 5253 |
| `src/Nankora.Booking` | Perfil, preços e orçamento (módulo Studio), agenda, reserva e comprovante | 5292 |
| `src/Nankora.Notification` | Consumidor dos eventos e envio de e-mails | 5293 |
| `src/Nankora.Assistant` | Chat do cliente, base de conhecimento por estúdio e Gemini | 5294 |

## Tecnologias

| Área | Em uso | Planejado |
|---|---|---|
| Aplicação | .NET 10, ASP.NET Core, Worker Service, YARP 2.3, Wolverine 6 | OpenAPI |
| Dados | PostgreSQL 18 com pgvector, EF Core 10, Row-Level Security, exclusion constraint |  |
| Mensageria | Kafka 4.4, outbox, inbox, retry e dead-letter | Runbook de reprocessamento |
| Identidade | Keycloak 26.8, OIDC com PKCE e BFF, client credentials entre serviços | Renovação de sessão |
| IA | Gemini 3.5 Flash-Lite pelo SDK `Google.GenAI`, atrás de `IChatClient`; OpenRouter como segundo provedor; `gemini-embedding-2` e busca no pgvector | Limites e avaliações no CI |
| Observabilidade | OpenTelemetry e Grafana (imagem `otel-lgtm`) | Alertas, Grafana Cloud |
| Arquivos e e-mail | MailKit (SMTP) e Mailpit local | Cloudflare R2 (SeaweedFS local), Resend ou Brevo |
| Testes e entrega | xUnit, Testcontainers, GitHub Actions (build e testes) | k6, deploy por serviço na VPS |

Wolverine fica na versão 6: a 7 exige Npgsql 11, que o provedor do EF Core 10 não acompanha.

## Como executar

Requer .NET 10 SDK e Docker Desktop.

1. Crie o `.env` e preencha todas as variáveis com senhas de desenvolvimento, só com letras e números:

```powershell
Copy-Item .env.example .env
```

2. Suba a infraestrutura:

```powershell
docker compose up -d
```

Os bancos e usuários só são criados quando o volume do PostgreSQL está vazio. Se você já tinha um volume antigo deste projeto, apague-o antes com `docker compose down -v` (isso apaga os dados locais). Vale para o banco `nankora_assistant`, que é novo.

3. Rode cada serviço em um terminal, a partir da raiz. Os serviços leem o `.env`, e o Booking aplica as migrações ao iniciar.

```powershell
dotnet run --project src/Nankora.Booking
```

```powershell
dotnet run --project src/Nankora.Gateway
```

```powershell
dotnet run --project src/Nankora.Notification
```

```powershell
dotnet run --project src/Nankora.Assistant
```

4. Peça um orçamento à tatuadora de teste `ana`, que já vem com uma tabela de preços:

```powershell
Invoke-RestMethod -Method Post -Uri http://localhost:5253/v1/public/ana/quotes -ContentType application/json -Body (@{ widthCm = 10; heightCm = 15; bodyPart = 'braco' } | ConvertTo-Json)
```

5. Para ir do pedido à sessão confirmada, use as telas do [nankora-web](https://github.com/jauregao/nankora-web): o cliente pede em http://localhost:4200/pedir/ana, a `ana` aprova no painel, o cliente marca o horário com o comprovante e a `ana` confirma.

6. Confira o resultado:

| Onde | O que ver |
|---|---|
| http://localhost:8025 | Os e-mails enviados (Mailpit) |
| http://localhost:5253/bff/login | Login com `ana` ou `bruno` e a senha `DEV_USER_PASSWORD` |
| http://localhost:5253/v1/bookings | As reservas de quem está logado |
| http://localhost:3000 | Grafana: o trace vai do gateway ao envio do e-mail |

### Área admin

A administração entra em http://localhost:4200/admin com o usuário `admin`, a senha `DEV_USER_PASSWORD` e um código de 6 dígitos. Preencha `ADMIN_CLIENT_SECRET` e `ADMIN_DEV_TOTP_SECRET` no `.env` (sem eles o Compose não sobe) e, se o Keycloak já existia, recrie-o com `docker compose up -d --force-recreate keycloak` (os usuários cadastrados no Keycloak local se perdem).

Para o aplicativo autenticador, o segredo vai em Base32:

```powershell
python -c "import base64,getpass; print(base64.b32encode(getpass.getpass('ADMIN_DEV_TOTP_SECRET: ').encode()).decode().rstrip('='))"
```

Em produção, o usuário de desenvolvimento não existe. Crie a conta já com o segundo fator, pela API de administração ou pelo `kcadm` (credencial do tipo `otp`): conta só com senha não consegue entrar.

### Assistente

Crie uma chave em https://aistudio.google.com/apikey e coloque em `GEMINI_API_KEY` no `.env`. Sem ela o serviço sobe e o chat responde 503.

```powershell
dotnet run --project src/Nankora.Assistant
```

O chat é `POST /v1/public/{slug}/chat` ([contrato](docs/api/README.md)), com login; na tela, fica em `/pedir/<slug>/chat`, aonde a página do tatuador leva.

Para usar o [OpenRouter](https://openrouter.ai/keys) no lugar do Gemini, preencha `OPENROUTER_API_KEY` e mude `ASSISTANT_PROVIDER` para `openrouter`. Ele é pago; o serviço nunca troca de provedor sozinho.

Para ver a base de conhecimento, deixe o Booking no ar e busque num estúdio publicado. O Assistant indexa pelo evento `StudioKnowledgeChanged`, ou na primeira busca de um estúdio ainda sem índice. `ana` tem o id abaixo:

```powershell
Invoke-RestMethod -Method Post -Uri http://localhost:5294/v1/dev/assistant/search -ContentType application/json -Body (@{ tenantId = '0f8b6c1e-3a52-4d7e-9b0a-5c2f1e7d4a10'; question = 'Qual o valor minimo?' } | ConvertTo-Json)
```

Se o `.env` é anterior a esta rota, acrescente `ASSISTANT_CLIENT_SECRET` e recrie o Keycloak e os tópicos com `docker compose up -d --force-recreate keycloak kafka-topics` (os usuários cadastrados no Keycloak local se perdem).

A rota de pergunta só existe em desenvolvimento e só conhece os estúdios fictícios `corvo` e `maresia`. A resposta traz o `traceId`, para abrir no Grafana: o trace mostra modelo, tokens e duração, sem o texto.

Na camada gratuita o Google pode usar o que é enviado para melhorar produtos: não escreva dado de pessoa real na pergunta.

A avaliação contra o modelo de verdade gasta cota e só roda a pedido:

```powershell
$env:NANKORA_EVAL = '1'; $env:GEMINI_API_KEY = Read-Host 'Chave' -MaskInput; dotnet test --solution Nankora.slnx
```

A avaliação do modelo chama o Gemini de verdade e só roda com `NANKORA_EVAL=1` e `GEMINI_API_KEY`. No GitHub, o workflow `avaliacao` usa o segredo `GEMINI_API_KEY` quando o PR mexe no assistente.

### Testes

Precisam só do Docker: sobem PostgreSQL e Kafka próprios.

```powershell
dotnet test --solution Nankora.slnx
```

### Dados e conta

Apagar a conta do cliente usa a credencial de serviço `nankora-booking`. Se o `.env` é anterior a ela, acrescente `BOOKING_CLIENT_SECRET` e recrie o Keycloak com `docker compose up -d --force-recreate keycloak` (os usuários cadastrados no Keycloak local se perdem).

A credencial tem o papel `manage-users` do Keycloak. Ele não se limita a apagar: quem tiver o segredo também cria e altera usuários.

Depois de restaurar um backup do banco, reaplique o que foi apagado a pedido: a tabela `erasures` lista o `sub` de cada cliente e o id de cada estúdio. Ela precisa ser copiada do banco atual antes da restauração.

### Testes de comportamento

Os testes das telas usam o [nankora-web](https://github.com/jauregao/nankora-web) clonado ao lado deste repositório (ou onde `WEB_DIR` apontar), com `npm ci` feito. No CI ele é baixado com uma deploy key só de leitura, guardada no segredo `WEB_DEPLOY_KEY`, no branch de mesmo nome, se houver.

Playwright contra o ambiente completo: login pela tela do Keycloak, chamadas pelo gateway, e-mails no Mailpit e o trace no Grafana. Os testes ligam e desligam os serviços sozinhos; pare os que estiverem rodando antes. Eles apagam as reservas do banco local ao começar.

```powershell
docker compose up -d
```

```powershell
dotnet build Nankora.slnx
```

```powershell
cd e2e; npm ci; npx playwright install chromium; npm test
```

No CI eles rodam a cada pull request. O relatório, com vídeos, capturas e traces, fica como artifact da execução e é ligado num comentário do PR.

## Demonstração

Um estúdio pronto, com um cliente em cada situação, para ver a plataforma inteira na sua máquina. As contas só existem no ambiente local.

Com o `.env`, a infraestrutura, os quatro serviços e o [nankora-web](https://github.com/jauregao/nankora-web) no ar (ver [Como executar](#como-executar)), rode, com Node 24:

```powershell
node demo/seed.mjs --apagar-tudo
```

> O script **apaga os dados locais** (bancos, contas de cliente e tatuador e e-mails) antes de criar a demonstração. A auditoria do admin fica. Rode de novo para voltar ao estado inicial: as datas são relativas ao dia em que ele roda.

### Contas

Senha de todas as contas abaixo: **`demo-nankora-2026`**. Entre em http://localhost:4200/login (depois de sair de uma conta, ou numa janela anônima para usar duas ao mesmo tempo).

**Tatuadora:** `tatuadora@nankora.test`, painel em http://localhost:4200/painel e página pública em http://ana.localhost:4200.

**Clientes**, cada um numa situação (pedidos em http://localhost:4200/meus-pedidos):

| Login | O que ver |
|---|---|
| `julia@nankora.test` | vários pedidos: pergunta do estúdio para responder, horário para marcar, sessão confirmada (remarcar ou cancelar) e concluída (cuidados) |
| `diego@nankora.test` | orçamento aprovado: marcar o horário com o comprovante, ou desistir |
| `rafael@nankora.test` | comprovante em análise (a tatuadora confirma ou recusa) |
| `tiago@nankora.test` | comprovante recusado: reenviar em até 24 horas |
| `helena@nankora.test` | o estúdio propôs outro horário: aceitar ou manter |
| `bianca@nankora.test` | projeto de 3 sessões: uma feita, uma marcada, uma por marcar |
| `marcos@nankora.test`, `paula@nankora.test` | pedido esperando resposta (o da Paula está para vencer) |
| `carla@nankora.test` | pergunta já respondida, com foto |
| `lucas@nankora.test` | várias sessões concluídas |
| `hoje@nankora.test` | sessão de hoje às 9h (a tatuadora conclui ou marca "não veio") |
| `sofia@nankora.test` | não compareceu |
| `andre@nankora.test` | o cliente cancelou a sessão: o orçamento volta a aprovado, para marcar de novo |
| `otavio@nankora.test` | o estúdio cancelou a sessão: o orçamento volta a aprovado, para marcar de novo |
| `priscila@nankora.test` | pedido recusado |
| `nina@nankora.test` | cliente desistiu do orçamento |
| `vencido@nankora.test` | aprovado e não marcado a tempo |
| `expirado@nankora.test` | pedido que o estúdio não respondeu |

No painel há também calendário com bloqueios, faturamento, taxa paga ao estúdio (com cobranças atrasadas e uma paga), flashes, galeria, editor da página, preços, configurações e uma conversa do assistente. Os e-mails ficam em http://localhost:8025.

### Admin

http://localhost:4200/admin, usuário `admin`, com a senha `DEV_USER_PASSWORD` do seu `.env` e o código de 6 dígitos gerado por:

```powershell
node demo/seed.mjs --codigo-admin
```

No piloto há um pedido pendente (`quer-entrar@nankora.test`) e um acesso revogado. Para ver o formulário de liberação de um estúdio novo, aprove o pendente, cadastre-se com esse e-mail, confirme pelo Mailpit e clique em "Criar meu estúdio" no painel.

## Rotas

Qualquer pessoa pode se cadastrar em http://localhost:4200/register: o e-mail de confirmação chega no Mailpit. Quem tatua cria o estúdio no painel, em "Criar meu estúdio". Para o login com Google, preencha `GOOGLE_CLIENT_ID`, `GOOGLE_CLIENT_SECRET` e `GOOGLE_LOGIN_ENABLED=true` no `.env` e recrie o Keycloak.

Para usar pelas telas, rode o [nankora-web](https://github.com/jauregao/nankora-web) com estes serviços no ar. O realm do Keycloak precisa ser reimportado se o contêiner já existia: `docker compose up -d --force-recreate keycloak`.

| Rota no gateway | Quem acessa |
|---|---|
| `GET /v1/public/{slug}` | Qualquer pessoa. Nome, apresentação, fuso e partes do corpo atendidas |
| `POST /v1/public/{slug}/quotes` | Qualquer pessoa. `{ widthCm, heightCm, bodyPart, color, shading }` → `{ minPrice, maxPrice, estimatedMinutes }` |
| `POST /v1/public/{slug}/chat` | Cliente com conta. Chat em streaming com o assistente ([contrato](docs/api/README.md)) |
| `/v1/orders`, `/v1/studio/orders` | Pedido de orçamento, do lado do cliente e do tatuador ([contrato](docs/api/README.md)) |
| `GET /v1/studio/assistant/conversations` | Tatuador. Conversas dos clientes nos últimos 30 dias |
| `GET /v1/orders/{id}/availability`, `POST .../booking`, `POST .../proof` | Cliente dono do pedido: horários livres, marcar com o comprovante e reenviar ([contrato](docs/api/README.md)) |
| `/v1/studio/home`, `/calendar`, `/slots`, `/sessions`, `/blocks` | Tatuador: o dia, o mês e as ações da agenda ([contrato](docs/api/README.md)) |
| `POST /v1/bookings/{id}/approve`, `/reject` | Tatuador logado. `reject` pede `{ text }`. O cliente tem 24 horas para reenviar |
| `GET /v1/bookings/{id}/proof` | Tatuador logado: baixa o comprovante de uma reserva sua |
| `GET`, `PUT /v1/studio/onboarding`, `POST .../submit` | Tatuador logado: formulário de liberação. Detalhes no [contrato](docs/api/README.md) |
| `GET`, `PUT /v1/studio/profile` | Tatuador logado: `{ displayName, bio }` |
| `GET`, `PUT /v1/studio/price-table` | Tatuador logado: a própria tabela de preços |
| `GET /v1/bookings?page=1` | Tatuador logado. 20 por página, datas mais à frente primeiro: `{ items, page, hasNext }` |
| `GET /bff/login`, `/bff/user`, `/bff/logout` | Sessão. `login?returnUrl=/caminho` volta para uma tela do front |

As rotas públicas somam um limite de 30 requisições por minuto por IP. Atrás de um proxy, o IP do visitante vem de `X-Forwarded-For`, aceito só da própria máquina ou das redes em `ForwardedHeaders__KnownNetworks` (CIDR, separadas por vírgula).

### Atrás de um proxy, em produção

O proxy termina o TLS, mantém o `Host` original e manda `X-Forwarded-For` e `X-Forwarded-Proto`. No gateway:

| Variável | Para quê |
|---|---|
| `ForwardedHeaders__KnownNetworks` | redes do proxy e do servidor da página, em CIDR |
| `AllowedHosts` | domínios aceitos, separados por `;` (o padrão aceita qualquer um) |
| `DataProtection__KeysPath` | pasta persistente das chaves dos cookies, a mesma entre as cópias |

Com o ambiente `Production`, os cookies só saem por HTTPS e as respostas levam HSTS.

A sessão do navegador dura o que durar a do Keycloak: o gateway renova o token de 15 minutos com o refresh token. Cai na saída, depois de 30 minutos sem uso ou em 10 horas.

Requisições que alteram dados com sessão aberta precisam do cabeçalho `X-CSRF`. O Booking tem ainda `/internal/...`, só para outros serviços, que o gateway não encaminha. O slug é resolvido no Booking; o gateway só repassa.

## Cálculo do orçamento

Os preços são em reais e o cálculo não usa IA ([ADR 0013](docs/adr/0013-orcamento-deterministico.md)):

1. `área equivalente` = largura × altura × fator da parte do corpo × fator de cor × fator de sombreado.
2. `preço` = o maior entre a taxa mínima e área equivalente × preço por cm².
3. A faixa é o preço mais ou menos a margem do tatuador, sem ficar abaixo da taxa mínima.
4. O tempo é a área equivalente dividida pelos cm² por hora, arredondado para a meia hora de cima.

Partes do corpo: `antebraco`, `braco`, `coxa`, `costas`, `costela`, `mao`, `pe`, `peito`, `perna` e `pescoco`. Cada tatuador publica só as que atende. A fórmula é uma hipótese: ainda falta conferi-la com preços reais de tatuadores.

## Arquitetura

Linhas tracejadas são o que ainda não foi feito.

```mermaid
flowchart TB
    web[Angular] --> gateway[Gateway YARP / BFF]
    gateway --> keycloak[Keycloak<br/>cadastro, e-mail e senha]
    gateway --> booking[Booking<br/>inclui o módulo Studio]
    admin[Área admin no Angular] --> gateway
    gateway --> keycloakAdmin[Keycloak realm nankora-admin<br/>senha e segundo fator]
    gateway --> assistant[Assistant]
    booking -- StudioKnowledgeChanged --> studioEvents[[Kafka: studio.events]]
    studioEvents --> assistant
    assistant -- conteúdo publicado --> booking
    assistant --> gemini[Gemini]
    assistant --> dbAssistant[(banco do Assistant<br/>pgvector)]
    booking --> dbBooking[(banco do Booking)]
    booking --> r2[Cloudflare R2<br/>comprovantes]
    booking -- eventos --> kafka[[Kafka: booking.events]]
    kafka --> notification[Notification]
    notification --> dbNotification[(banco do Notification)]
    notification -- consulta contato --> booking
    notification --> email[Provedor de e-mail]
```

Os bancos ficam na mesma instância PostgreSQL. Todos os serviços enviarão traces, métricas e logs por OpenTelemetry.

## Principais decisões

| Decisão | Motivo | ADR |
|---|---|---|
| Microsserviços, cada um com banco e deploy próprios | Requisito do projeto | [0001](docs/adr/0001-microsservicos.md) |
| PostgreSQL em vez de SQL Server | Exclusion constraint para a agenda, Row-Level Security para os tenants e pgvector para o RAG no mesmo banco | [0002](docs/adr/0002-postgresql.md) |
| Kafka com Wolverine | Outbox, inbox e retry sem código próprio | [0004](docs/adr/0004-kafka-e-wolverine.md) |
| Isolamento por tenant com RLS | Um filtro esquecido não vaza dados | [0003](docs/adr/0003-isolamento-por-tenant.md) |
| Página do tatuador montada no servidor, só com dados públicos (proposto) | Busca e prévia de link | [0032](docs/adr/0032-pagina-publica-no-servidor.md) |
| Orçamento por tabela de regras | Preço previsível e testável | [0013](docs/adr/0013-orcamento-deterministico.md) |
| `Idempotency-Key` no PostgreSQL | Reenvio não duplica reserva | [0011](docs/adr/0011-idempotencia.md) |
| Exclusion constraint na agenda | Impede double booking no banco | [0006](docs/adr/0006-agenda-sem-double-booking.md) |
| Comprovante em vez de pagamento | A plataforma não lida com dinheiro | [0007](docs/adr/0007-comprovante-sem-pagamento.md) |
| Dados pessoais fora dos eventos | O Kafka guarda histórico | [0014](docs/adr/0014-dados-pessoais-fora-dos-eventos.md) |
| Estúdio pelo usuário logado, e não por claim | Permite cadastro aberto sem escrever no Keycloak | [0016](docs/adr/0016-estudio-pelo-usuario.md) |
| Rascunho solto, publicação conferida | Parar no meio sem pôr dado incompleto no ar | [0019](docs/adr/0019-rascunho-e-publicacao-do-estudio.md) |
| Cadastro e senha no Keycloak | Nenhuma senha passa pelo nosso código | [0017](docs/adr/0017-cadastro-no-keycloak.md) |
| Modelo atrás de `IChatClient` | Trocar de provedor sem mexer nas regras; telemetria sem o texto | [0018](docs/adr/0018-assistente-com-gemini.md) |
| Limite por IP, teto diário e CAPTCHA no chat; conversas guardadas por 30 dias | A cota do modelo é de todos os estúdios, e o tatuador precisa ver o que o assistente respondeu | [0022](docs/adr/0022-protecao-do-chat.md) |
| Chat sem conversa no servidor, com o resumo por ferramenta e sem preço | O preço sai do tatuador no orçamento; nada do cliente é guardado antes do pedido | [0021](docs/adr/0021-conversa-do-cliente.md) |
| Conteúdo do estúdio buscado pela API, indexado com o tenant em cada trecho | Nada de texto no Kafka, chave Pix fora do modelo e um estúdio nunca vê o de outro | [0020](docs/adr/0020-base-de-conhecimento.md) |
| Docker Compose numa VPS | Menos operação; Kubernetes fica para depois | [0010](docs/adr/0010-hospedagem-e-recuperacao.md) |
| Área admin em realm próprio, com segundo fator obrigatório e auditoria que só acrescenta | A administração atravessa estúdios | [0033](docs/adr/0033-area-admin.md) |
| Cobrança dos tatuadores no MVP 2, com as telas zeradas | Não inventar dado financeiro | [0034](docs/adr/0034-cobranca-adiada.md) |
| Sem dado de saúde: ficha e termo em papel; o nome civil só aparece ao estúdio na conferência do comprovante | Menos dado sensível para guardar e proteger | [0029](docs/adr/0029-sem-dado-de-saude-e-cadastro-do-cliente.md) |
| Prazos de guarda aplicados por uma tarefa diária; exclusão anonimiza e mantém valores e datas | O faturamento fechado não muda e o dado pessoal não se acumula | [0028](docs/adr/0028-guarda-e-exclusao-de-dados.md) |
| Taxa do estúdio em períodos fechados, com o modelo e o valor da época | Mudar a taxa não muda o que já passou | [0030](docs/adr/0030-taxa-do-estudio.md) |
| Quem não manda o e-mail desligado é o Notification; o Booking continua publicando | Os eventos não mudam de sentido conforme a preferência | [0031](docs/adr/0031-preferencias-de-notificacao-e-chat.md) |

## Documentação

- [Decisões de arquitetura](docs/adr/README.md)
- [Contrato da API](docs/api/README.md)
- [Contratos de eventos](docs/events/README.md)
