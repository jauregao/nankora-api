# 0028. Guarda, exportação e exclusão de dados

- **Status:** Aceito
- **Data:** 2026-12-29

## Contexto

O sistema guarda dado de cliente e de tatuador sem prazo de fim, fora as conversas do assistente (30 dias, [0022](0022-protecao-do-chat.md)). O comprovante ([0007](0007-comprovante-sem-pagamento.md)) ficou com o prazo por definir. Dado de saúde não é guardado ([0029](0029-sem-dado-de-saude-e-cadastro-do-cliente.md)). A política de privacidade promete baixar e apagar os dados, o que ainda não existe, e mostra "[prazos a definir]".

Os prazos abaixo são uma escolha de projeto de estudo e não passaram por advogado.

## Decisão

### Prazos

| Dado | Fica até | Depois |
|---|---|---|
| Comprovante (arquivo) | 90 dias depois da sessão, do cancelamento ou da expiração da reserva | Arquivo apagado; a reserva fica |
| Fotos de referência, ideia e mensagens de pedido sem tatuagem (recusado, desistido, expirado, vencido) | 90 dias depois do encerramento | Apagadas |
| Os mesmos dados de pedido com sessão realizada | 1 ano depois da última sessão | Apagados |
| Nome civil, nome social, e-mail, número de contato e data de nascimento do cliente | 2 anos depois do último movimento | Anonimizados; valores, datas e situação ficam para o faturamento |
| Pedido de acesso ao piloto não aprovado | 6 meses | Apagado |
| Chaves de idempotência | 30 dias | Apagadas |
| Conversas do assistente | 30 dias (como hoje) | Apagadas |
| Backups do banco | 30 dias | Sobrescritos |

Uma tarefa no Booking, como a de expiração, aplica os prazos uma vez por dia, um estúdio por transação (RLS). Rodar duas vezes não muda o resultado.

### Exportar

- O próprio usuário baixa, logado, um `.zip` com um JSON e os arquivos dele. Nada vai por e-mail: o pacote pode ter comprovante.
- O cliente recebe os pedidos de todos os estúdios. O tatuador recebe o estúdio e os pedidos recebidos, sem o nome civil de quem usa nome social.

### Cliente apaga os dados

- Recusado enquanto houver sessão confirmada no futuro ou comprovante em análise: cancele antes.
- Vale para todos os estúdios de uma vez e não tem volta: apaga fotos, comprovantes, mensagens e o texto da ideia; anonimiza os dados de cadastro.
- Apaga a conta no Keycloak, a não ser que a mesma conta tenha um estúdio ([0025](0025-contas-e-enderecos.md)). Para isso o Booking ganha uma credencial de serviço que só apaga usuários.
- Conversas do assistente não são ligadas à conta: não dá para separar as de uma pessoa, e elas vencem em 30 dias.

### Tatuador exclui o estúdio

- Recusado enquanto houver sessão confirmada no futuro, para os clientes serem avisados pelo cancelamento.
- A página sai do ar na hora. Somem configurações, mídias, página, pedidos, reservas e comprovantes do estúdio; o Assistant apaga a base de conhecimento e as conversas ao receber um evento `StudioDeleted`, só com o id ([0014](0014-dados-pessoais-fora-dos-eventos.md)).
- O cliente deixa de ver os pedidos daquele estúdio.
- O endereço (slug) fica reservado, para ninguém se passar pelo estúdio antigo.

### Backups

Uma tabela guarda o id e a data do que foi apagado a pedido, sem dado pessoal. Depois de restaurar um backup ([0010](0010-hospedagem-e-recuperacao.md)), o runbook reaplica essa lista.

## Consequências

- Passado o prazo, o comprovante não serve mais de prova numa discussão sobre o sinal.
- O que já foi enviado ao Google na camada gratuita não é apagado por aqui.
- A exclusão apaga arquivos no bucket antes de confirmar a transação; se o banco falhar, o pedido é repetido.
- Os textos de privacidade e termos passam a mostrar estes prazos.

## Alternativas

- **Sem prazo, só exclusão a pedido:** mais simples, mas o dado pessoal se acumula sem uso.
- **Mandar a exportação por e-mail, como no desenho:** deixaria comprovante e dados pessoais na caixa de entrada.
- **Apagar os pedidos inteiros do cliente:** o faturamento do estúdio mudaria depois de fechado.
