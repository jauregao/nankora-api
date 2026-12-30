# 0036. Histórico do chat no servidor e teto por conta

- **Status:** Aceito
- **Data:** 2026-12-30

## Contexto

O navegador mandava o histórico inteiro (ADR 0021): dava para inventar falas do assistente, gastar mais tokens por chamada e deixar texto falso nas conversas que o tatuador lê. E uma conta sozinha gastava as 200 mensagens diárias do estúdio.

## Decisão

- Do navegador só entra a pergunta nova. O que veio antes é o que o Assistant guardou.
- A conversa fica ligada à conta que começou. Outra conta não a continua nem a sobrescreve.
- Cada conta manda até 40 mensagens por dia (`Assistant:DailyLimitPerAccount`). Quem passa disso não consome a cota do estúdio.
- O teste do tatuador no próprio estúdio não é guardado, usa o histórico do navegador e não entra no teto por conta.

## Consequências

- Se o modelo falhar, a pergunta daquela vez não fica no histórico.
- A contagem por conta guarda o identificador dela só até o dia virar.
- Apagar a conta ainda não apaga as conversas.

Substitui, do 0021, o histórico mandado pelo navegador.
