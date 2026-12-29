# 0024. O pedido é aprovado antes de haver horário

- **Status:** Aceito
- **Data:** 2026-12-28

## Contexto

Na primeira versão o cliente reservava um horário pelo formulário, sem o tatuador ter visto a ideia. Valor e duração de uma tatuagem dependem do que será feito.

## Decisão

- O cliente manda um **pedido**: ideia, local, tamanho, cor, sombra e até 3 fotos. Vê a faixa de preço sem conta e entra só ao enviar.
- O tatuador responde: **aprova** com um valor dentro da faixa que o cliente viu e a duração da sessão, **pergunta** ou **recusa** com motivo. Situações: `Enviado` ⇄ `InfoPedida` → `Aprovado` ou `Recusado`.
- O horário vem depois da aprovação (próxima etapa). Até lá, a página pública não marca horário. A reserva e o comprovante continuam na API.
- O pedido fica no tenant do estúdio, com Row-Level Security. `client_orders`, sem RLS, diz em que estúdio está cada pedido de um usuário.
- A conta do cliente mora no endereço principal. O chat também passa a exigir login.
- Fotos só em JPEG ou PNG, até 5 MB, guardadas sem os metadados (local, aparelho, data) e servidas apenas ao dono e ao estúdio.
- Um evento, `OrderChanged`, sem dados pessoais (ADR 0014). Perguntas, motivos e recados não vão no e-mail.

## Consequências

- Quem quer só um horário precisa passar pelo pedido.
- Pedidos sem resposta não vencem sozinhos ainda.
- O papel `tatuador` continua sendo dado a toda conta nova; quem é cliente não cria estúdio sem convite (ADR 0023).
- Para evitar acúmulo, cada cliente tem até 5 pedidos abertos por estúdio.
- Se o banco falhar depois do envio das fotos, sobram arquivos sem pedido no armazenamento.
