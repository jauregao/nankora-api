# Registros de decisão de arquitetura

"Aceito" é decisão já aprovada. "Proposto" aguarda aprovação.

## Objetivo

Registrar cada decisão de arquitetura com contexto, escolha e consequências, para que o motivo não se perca.

## Tecnologias

Markdown, versionado junto do código. Os diagramas usam Mermaid.

## Como usar

Não há nada para executar. Para uma decisão nova, crie `NNNN-titulo.md` com o próximo número, com Status, Data, Contexto, Decisão e Consequências, e acrescente a linha na tabela abaixo.

## Arquitetura

Visão resumida; o diagrama completo está no [README principal](../../README.md#arquitetura).

```mermaid
flowchart LR
    web[Angular] --> gateway[Gateway]
    gateway --> booking[Booking]
    booking -- Kafka --> notification[Notification]
    gateway -.-> assistant[Assistant]
```

## Principais decisões

| ADR | Decisão | Status |
|---|---|---|
| [0001](0001-microsservicos.md) | Microsserviços | Aceito |
| [0002](0002-postgresql.md) | PostgreSQL como banco | Aceito |
| [0003](0003-isolamento-por-tenant.md) | Isolamento por tenant | Aceito |
| [0004](0004-kafka-e-wolverine.md) | Kafka com Wolverine | Aceito |
| [0005](0005-versionamento-de-contratos.md) | Versionamento de eventos e APIs | Aceito |
| [0006](0006-agenda-sem-double-booking.md) | Agenda sem double booking | Aceito |
| [0007](0007-comprovante-sem-pagamento.md) | Comprovante em vez de pagamento | Aceito |
| [0008](0008-autenticacao-com-keycloak-e-bff.md) | Keycloak e BFF | Aceito |
| [0009](0009-observabilidade.md) | Observabilidade com OpenTelemetry | Aceito |
| [0010](0010-hospedagem-e-recuperacao.md) | Hospedagem e recuperação | Aceito |
| [0011](0011-idempotencia.md) | Idempotência | Aceito |
| [0012](0012-sem-redis-e-pgbouncer.md) | Sem Redis e PgBouncer por enquanto | Aceito |
| [0013](0013-orcamento-deterministico.md) | Orçamento determinístico | Aceito |
| [0014](0014-dados-pessoais-fora-dos-eventos.md) | Dados pessoais fora dos eventos | Aceito |
| [0015](0015-recusa-e-lembretes.md) | Horário durante a recusa e lembretes | Aceito |
| [0016](0016-estudio-pelo-usuario.md) | Estúdio pelo usuário logado | Aceito |
| [0017](0017-cadastro-no-keycloak.md) | Cadastro e senha no Keycloak | Aceito |
| [0018](0018-assistente-com-gemini.md) | Assistente com Gemini atrás de `IChatClient` | Aceito |
| [0019](0019-rascunho-e-publicacao-do-estudio.md) | Rascunho solto, publicação conferida | Aceito |
| [0020](0020-base-de-conhecimento.md) | Base de conhecimento do assistente | Aceito |
| [0021](0021-conversa-do-cliente.md) | Conversa do cliente com o assistente | Aceito |
| [0022](0022-protecao-do-chat.md) | Proteção do chat e conversas guardadas | Aceito |
| [0023](0023-piloto-por-convite.md) | Piloto gratuito por convite | Aceito |
| [0024](0024-pedido-antes-do-horario.md) | O pedido é aprovado antes de haver horário | Aceito |
| [0025](0025-contas-e-enderecos.md) | Uma conta para cliente e tatuador; pedido e chat no endereço principal | Aceito |
| [0026](0026-marcar-horario.md) | Horário marcado no pedido aprovado, com o comprovante junto | Aceito |
| [0027](0027-sessoes-agenda-e-ficha.md) | Várias sessões, agenda do tatuador e ficha de saúde | Aceito |
| [0028](0028-guarda-e-exclusao-de-dados.md) | Guarda, exportação e exclusão de dados | Aceito |
| [0029](0029-sem-dado-de-saude-e-cadastro-do-cliente.md) | Sem dado de saúde; o que se guarda do cliente | Aceito |
| [0030](0030-taxa-do-estudio.md) | Taxa que o tatuador paga ao estúdio | Aceito |
| [0031](0031-preferencias-de-notificacao-e-chat.md) | Preferências de e-mail e chat desligável | Aceito |
| [0032](0032-pagina-publica-no-servidor.md) | Página do tatuador montada no servidor | Aceito |
| [0033](0033-area-admin.md) | Área admin: realm próprio, segundo fator e auditoria | Aceito |
| [0034](0034-cobranca-adiada.md) | Cobrança dos tatuadores fica para o MVP 2 | Aceito |
| [0035](0035-prazo-de-conferencia-do-comprovante.md) | Prazo de conferência do comprovante | Aceito |
| [0036](0036-historico-do-chat-no-servidor.md) | Histórico do chat no servidor e teto por conta | Aceito |
| [0037](0037-cliente-no-endereco-do-estudio.md) | Cliente no endereço do estúdio | Aceito |
