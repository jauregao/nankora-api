# 0001. Microsserviços

- **Status:** Aceito
- **Data:** 2026-12-27

## Contexto

Microsserviços são requisito fundamental do case. A API única com módulos, considerada antes, não atende.

## Decisão

Três serviços de negócio atrás do Gateway (YARP): Booking (com Studio como módulo interno: perfil, preços e orçamento), Notification e, na fase dele, Assistant. Cada um tem seu banco e seu deploy, e não acessa o banco de outro. Keycloak é usado pronto.

## Consequências

- Demonstra chamadas entre serviços, mensageria, contratos e rastreamento distribuído.
- Não há transação entre serviços.
- Preço, duração e reserva ficam no mesmo serviço, sem chamada de rede entre eles.
- Até o Assistant existir, rodam dois serviços de negócio.
- Há mais base para manter, mais memória e autenticação entre serviços.
