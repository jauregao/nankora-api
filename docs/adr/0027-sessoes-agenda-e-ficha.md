# 0027. Várias sessões, agenda do tatuador e ficha de saúde

- **Status:** Aceito
- **Data:** 2026-12-29

## Contexto

O desenho do painel (quadros C1 a C6) pede que o tatuador remarque, cancele, conclua e bloqueie horários, divida um projeto em várias sessões e leia a ficha de saúde do cliente. Até aqui um pedido tinha uma reserva só (ADR 0026) e não se guardava dado de saúde.

## Decisão

**Sessões**

- O tatuador escolhe o número de sessões ao aprovar. O valor se divide entre elas e o sinal é por sessão.
- Cada reserva tem o número da sessão. A primeira é marcada pelo cliente, com o sinal; as seguintes, pelo estúdio.
- A situação do pedido sai das sessões dele, num lugar só (`Sessions.StatusOfAsync`).

**Agenda**

- Remarcar é uma proposta: o horário antigo vale até o cliente aceitar, e os dois ficam reservados enquanto isso.
- Cancelar exige motivo e libera o horário; o pedido volta a poder marcar.
- Concluída e falta só valem depois que a sessão começou.
- Bloqueio não pode passar por cima de sessão. Como a exclusion constraint não enxerga bloqueios nem propostas, toda mudança de agenda pega antes um advisory lock do estúdio.
- Pedido sem resposta expira no prazo que o estúdio informou no formulário (3 dias se não houver).

**O que o cliente muda sozinho**

- Recusa o orçamento aprovado enquanto nenhuma sessão aconteceu, com motivo opcional. O pedido fica como desistido.
- Cancela a próxima sessão marcada, a qualquer momento e sem motivo. O sinal é acertado fora da plataforma ([0007](0007-comprovante-sem-pagamento.md)).
- Remarca direto uma sessão confirmada, para um horário livre, até 48 horas antes. Depois disso, fala com o estúdio.
- O tatuador recebe um e-mail nos três casos.

**Ficha de saúde**

- O cliente preenche depois do orçamento aprovado, aceita o termo, pode reenviar e pode apagar.
- O conteúdo é gravado cifrado com AES-GCM, com o pedido como dado associado, numa tabela com RLS. A chave vem de `Health:Key` (32 bytes em base64).
- Só o dono do pedido e o estúdio dele leem. Cada leitura do estúdio fica em `health_accesses`.
- Nada da ficha vai para evento, e-mail, log ou assistente (ADR 0014).

## Consequências

- Perder a chave `Health:Key` perde as fichas. Ela precisa estar no backup de segredos, separada do banco.
- Não há rotação de chave: trocar exige recifrar as fichas.
- O registro de acessos não tem tela; é consultado no banco.
- Não há prazo de guarda: a ficha fica até o cliente apagar. O prazo será decidido junto com a exportação e exclusão de dados.
- Se o lock por estúdio virar gargalo, ele precisa ser revisto; hoje cada estúdio é uma pessoa.
