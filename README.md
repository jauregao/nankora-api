# inkora-api

Back-end da Inkora. O front-end fica no repositório [inkora-web](https://github.com/jauregao/inkora-web).

> **Estado atual:** os projetos têm só o boilerplate dos templates. As tecnologias planejadas, as decisões e o diagrama abaixo descrevem a arquitetura alvo.

## Objetivo

Plataforma multi-tenant de orçamento e agenda para tatuadores: o cliente calcula o orçamento, reserva um horário e envia o comprovante do sinal; o tatuador valida no painel. A plataforma não processa pagamentos.

É principalmente um projeto de estudo, para praticar microsserviços, mensageria, observabilidade, multi-tenancy, concorrência, segurança e IA com RAG.

## Serviços

| Projeto | Papel | Porta local |
|---|---|---|
| `src/Inkora.Gateway` | Gateway e BFF | 5253 |
| `src/Inkora.Booking` | Perfil, preços e orçamento (módulo Studio), agenda, reserva e comprovante | 5292 |
| `src/Inkora.Notification` | Consumidor dos eventos e envio de e-mails | sem HTTP |
| Assistant (ainda não criado) | Chat e RAG | a definir |

## Tecnologias

| Área | Já no repositório | Planejado |
|---|---|---|
| Aplicação | .NET 10, ASP.NET Core, Worker Service, OpenAPI | YARP, Wolverine |
| Dados | PostgreSQL 18 com pgvector (Compose) | Row-Level Security, exclusion constraint |
| Mensageria | Kafka 4.4 (Compose) | Outbox, inbox, retry, dead-letter |
| Identidade | Keycloak 26.8 (Compose) | OIDC com BFF, link mágico |
| Observabilidade | | OpenTelemetry, Grafana |
| Arquivos e e-mail | | Cloudflare R2 (SeaweedFS local), Resend ou Brevo |
| Testes e entrega | | Testcontainers, k6, CI/CD, deploy por serviço na VPS |

## Como executar

Requer .NET 10 SDK e Docker.

1. Crie o `.env` e preencha as duas senhas:

```powershell
Copy-Item .env.example .env
```

2. Suba PostgreSQL, Kafka e Keycloak:

```powershell
docker compose up -d
```

3. Rode cada serviço em um terminal:

```powershell
dotnet run --project src/Inkora.Booking
```

```powershell
dotnet run --project src/Inkora.Gateway
```

```powershell
dotnet run --project src/Inkora.Notification
```

Por enquanto os serviços não se conectam à infraestrutura nem entre si, então rodam mesmo sem os passos 1 e 2. Para conferir, abra `http://localhost:5292/weatherforecast` (Booking) e `http://localhost:5253` (Gateway).

## Arquitetura

Linhas tracejadas são o que só entra na fase do assistente.

```mermaid
flowchart TB
    web[Angular] --> gateway[Gateway YARP / BFF]
    gateway --> keycloak[Keycloak]
    gateway --> booking[Booking<br/>inclui o módulo Studio]
    gateway -.-> assistant[Assistant]
    assistant -.-> booking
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
| Exclusion constraint na agenda | Impede double booking no banco | [0006](docs/adr/0006-agenda-sem-double-booking.md) |
| Comprovante em vez de pagamento | A plataforma não lida com dinheiro | [0007](docs/adr/0007-comprovante-sem-pagamento.md) |
| Dados pessoais fora dos eventos | O Kafka guarda histórico | [0014](docs/adr/0014-dados-pessoais-fora-dos-eventos.md) |
| Docker Compose numa VPS | Menos operação; Kubernetes fica para depois | [0010](docs/adr/0010-hospedagem-e-recuperacao.md) |

## Documentação

- [Decisões de arquitetura](docs/adr/README.md)
- [Contratos de eventos](docs/events/README.md)
