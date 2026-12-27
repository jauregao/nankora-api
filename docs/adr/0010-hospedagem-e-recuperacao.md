# 0010. Hospedagem e recuperação

- **Status:** Aceito
- **Data:** 2026-12-27

## Contexto

Orçamento de cerca de R$ 40 por mês, tráfego baixo e foco em estudo.

## Decisão

Docker Compose em uma VPS, preparada por um script, com 1 réplica de cada peça. Segredos no GitHub e na VPS; Kafka só na rede interna. `pg_dump` de hora em hora para o R2. RPO de 1 hora e RTO de algumas horas.

## Consequências

- A VPS é ponto único de falha, e cada deploy deixa o sistema alguns segundos fora.
- Se a VPS morrer, até 1 hora de reservas pode se perder.
- Restauração testada antes do piloto e depois todo mês.
- Após restaurar, um runbook lista comprovantes sem reserva.
- Kubernetes, réplicas, WAL e deploy sem queda ficam na fase extra.
