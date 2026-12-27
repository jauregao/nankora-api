# inkora-api

Back-end da Inkora, plataforma multi-tenant de orçamento e agenda para tatuadores. O front-end fica no repositório `inkora-web`.

| Projeto | Papel |
|---|---|
| `src/Inkora.Gateway` | Gateway e BFF |
| `src/Inkora.Api` | API com os módulos Studio, Booking e Assistant |
| `src/Inkora.Notification` | Consumidor dos eventos e envio de e-mails |

Por enquanto os projetos têm só o boilerplate dos templates.

## Rodar localmente

Requer .NET 10 SDK e Docker.

```powershell
Copy-Item .env.example .env
```

Preencha as senhas no `.env` e suba a infraestrutura (PostgreSQL, Kafka e Keycloak):

```powershell
docker compose up -d
```

```powershell
dotnet run --project src/Inkora.Api
```

## Documentação

- [Decisões de arquitetura](docs/adr/README.md)
- [Contratos de eventos](docs/events/README.md)
