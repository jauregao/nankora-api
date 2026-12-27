# 0014. Dados pessoais fora dos eventos

- **Status:** Aceito
- **Data:** 2026-12-27

## Contexto

O Notification precisa do destinatário e, para o cliente, do link mágico. Colocar isso no evento guardaria dado pessoal e segredo no Kafka e no dead-letter.

## Decisão

Os eventos levam só identificadores e dados da reserva. Na hora de enviar, o Notification consulta uma rota interna do Booking, que devolve o contato e o link do cliente e o e-mail do tatuador.

## Consequências

- Exclusão de dados (LGPD) não depende do Kafka.
- O envio passa a depender do Booking no ar; a falha é coberta por retry e dead-letter.
- A rota interna precisa de autenticação entre serviços.

## Alternativa

Evento com o contato: menos acoplamento, mas dado pessoal retido no tópico.
