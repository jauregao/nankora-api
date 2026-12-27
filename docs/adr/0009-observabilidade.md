# 0009. Observabilidade com OpenTelemetry

- **Status:** Aceito
- **Data:** 2026-12-27

## Contexto

É preciso seguir uma requisição através dos serviços e do Kafka.

## Decisão

OpenTelemetry num projeto `ServiceDefaults`, com OTel Collector. Grafana, Prometheus, Loki e Tempo localmente; Grafana Cloud em produção. Logs sem dados pessoais. SLOs: 99,5% de disponibilidade, p95 abaixo de 500 ms, e-mail em até 2 minutos. Alertas por e-mail e Telegram.

## Consequências

- Poupa memória da VPS.
- Produção depende dos limites do plano gratuito.
- Sem plantão.
