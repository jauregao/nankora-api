# 0013. Orçamento determinístico

- **Status:** Aceito
- **Data:** 2026-12-27

## Contexto

O preço mostrado ao cliente precisa ser previsível e testável.

## Decisão

O módulo Studio, no serviço Booking, calcula o preço a partir de uma tabela de regras. O LLM, na fase do assistente, só coleta os dados e explica o resultado.

## Consequências

- Regras testáveis com exemplos reais.
- Depende de o preço dos tatuadores caber em uma tabela, o que ainda não foi validado em entrevistas.
