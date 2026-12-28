# 0007. Comprovante em vez de pagamento

- **Status:** Aceito
- **Data:** 2026-12-27

## Contexto

A plataforma não pode processar pagamentos.

## Decisão

O cliente paga fora e envia o comprovante; o tatuador confere no próprio banco e aprova ou recusa. Arquivos em bucket privado com API S3 (SeaweedFS local, Cloudflare R2 em produção), com limite de tipo e tamanho, checagem de conteúdo e URL de curta duração.

## Consequências

- O download passa pela API, com o login do tatuador, em vez de uma URL assinada: o bucket não precisa ser alcançável pelo navegador.

- Sem integração financeira.
- A confirmação depende do tatuador; em EmAnalise a reserva não expira sozinha.
- O arquivo é dado pessoal e precisa de prazo de retenção, ainda a definir.
