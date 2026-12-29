# 0034. Cobrança dos tatuadores fica para o MVP 2

- **Status:** Proposto
- **Data:** 2026-12-29

## Contexto

Há desenho e rascunho para assinatura com o Asaas, teste de 14 dias, só leitura por atraso e cupons. A integração não entra no MVP 1.

## Decisão

- Nada é integrado nem cobrado: sem chamada a gateway de pagamento, webhook, teste com prazo ou bloqueio por atraso.
- As telas de cobrança (administração e `/painel/assinatura`) ficam prontas e zeradas, sem valor, fatura, cartão ou data e sem botão que finja cobrar.
- A suspensão manual pela administração já vale ([0033](0033-area-admin.md)).

## Consequências

- A integração alimenta as telas que existem e ganha um ADR próprio com o desenho da assinatura.
- A faixa de teste, atraso e só leitura está no código, mas não aparece enquanto não houver quem informe a situação.

## Alternativas

- **Telas com dados de demonstração:** dariam a entender que há cobrança.
