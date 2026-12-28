# 0018. Assistente com Gemini atrás de IChatClient

- **Status:** Aceito
- **Data:** 2026-12-28

## Contexto

O assistente é parte central do produto. Por enquanto o modelo precisa ser gratuito.

## Decisão

Um serviço próprio, `Nankora.Assistant`, com banco `nankora_assistant` (pgvector). O modelo é o `gemini-3.5-flash-lite`, pelo SDK oficial `Google.GenAI`, atrás de `IChatClient`. A telemetria registra modelo, tokens e duração, nunca o texto. O OpenRouter é um segundo provedor, pago, escolhido por `ASSISTANT_PROVIDER`; não há troca automática, para não gastar sem pedir. Um conjunto de avaliação com estúdios fictícios mede o que o modelo não pode fazer: inventar preço, falar de outro estúdio, orientar sobre saúde, sair do assunto ou revelar as instruções.

## Consequências

- Na camada gratuita o Google pode usar o que é enviado. Só dado fictício até ativar a camada paga, o que é condição para clientes reais.
- A avaliação real não roda no CI por enquanto: gasta cota e a resposta varia. Entra na IA-4.
- A pergunta de teste só existe em desenvolvimento, sem login e sem rota no gateway. O chat de verdade, com limite de uso, chega na IA-3.
