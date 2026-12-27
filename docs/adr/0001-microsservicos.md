# 0001. API modular, Notification e Gateway

- **Status:** Aceito
- **Data:** 2026-12-27

## Contexto

O projeto é principalmente para estudo e precisa mostrar conceitos de sistemas distribuídos sem repetir a mesma infraestrutura em muitos serviços.

## Decisão

Três peças próprias: Gateway (YARP), uma API com os módulos Studio, Booking e Assistant, e o Notification, que consome o Kafka. Cada módulo tem seu schema e não acessa as tabelas do outro. Keycloak é usado pronto.

## Consequências

- Mantém mensageria, contratos e rastreamento distribuído.
- Menos código de base, deploy e memória.
- Os módulos podem virar serviços depois, se houver motivo.
- Uma falha na API derruba orçamento, reserva e assistente juntos.
