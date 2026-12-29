# 0021. Conversa do cliente com o assistente

- **Status:** Aceito
- **Data:** 2026-12-28

## Contexto

O cliente muitas vezes chega sem saber o que quer. O chat tira dúvidas, ajuda a definir a ideia e leva ao formulário do pedido ([0024](0024-pedido-antes-do-horario.md)).

## Decisão

- `POST /v1/public/{slug}/chat` pelo gateway, com login ([0025](0025-contas-e-enderecos.md)) e resposta em SSE.
- O navegador manda o histórico a cada mensagem.
- E-mail, telefone e documento são apagados das mensagens antes de irem para o modelo.
- A cada mensagem, os quatro trechos mais próximos do estúdio entram nas instruções.
- Duas ferramentas: `estimar_duracao`, que consulta o Booking, e `resumir_pedido`, que mostra o resumo ao cliente. No máximo três voltas por resposta.
- O chat não dá faixa de preço: o orçamento sai do tatuador. Só o preço mínimo, que o estúdio informou.
- Sem o assistente, a página continua: o formulário não depende dele.

## Consequências

- O cliente pode forjar falas anteriores do assistente, mas só na própria conversa.
- Recarregar a página apaga a conversa. O navegador só a guarda quando a sessão expira, para voltar depois do login.
- O resumo de `resumir_pedido` começa o formulário do pedido; as imagens de referência são anexadas lá.
- Guardar as conversas para o tatuador é decidido no [0022](0022-protecao-do-chat.md).
