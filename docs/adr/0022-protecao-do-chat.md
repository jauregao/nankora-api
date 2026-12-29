# 0022. Proteção do chat e conversas guardadas

- **Status:** Proposto
- **Data:** 2026-12-28

## Contexto

O chat é aberto a qualquer conta, gasta uma cota de modelo dividida entre todos os estúdios e responde em nome do tatuador.

## Decisão

- Login obrigatório e 10 mensagens por minuto por usuário no gateway (ADR 0025).
- Teto diário de 200 mensagens por estúdio e 1000 no total, contado no banco do Assistant (`Assistant:DailyLimitPerStudio`, `Assistant:DailyLimit`).
- CAPTCHA (Cloudflare Turnstile) na primeira mensagem, ligado só com as duas chaves no ambiente.
- A resposta é cortada se repetir as instruções. As instruções proíbem preço calculado, dado pessoal e orientação médica.
- Avaliação com o modelo de verdade no GitHub quando o PR mexe no assistente.
- Conversas guardadas por 30 dias, sem os contatos, com Row-Level Security; só o tatuador do estúdio lê. O tatuador testa o próprio assistente sem guardar nada.
- Com erro ou cota estourada, o cliente usa o formulário da mesma página.

## Consequências

- Quem conhece o id de uma conversa continua nela sem novo CAPTCHA; os limites continuam valendo.
- O teto conta mensagens, não tokens.
- A limpeza das conversas vencidas acontece quando o estúdio lê ou grava.
- O corte por vazamento das instruções só reconhece a cópia literal do marcador.
