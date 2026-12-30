# 0030. Taxa que o tatuador paga ao estúdio

- **Status:** Aceito
- **Data:** 2026-12-29

## Contexto

Muitos tatuadores pagam para tatuar em um estúdio: por dia, por mês ou uma porcentagem de cada tattoo. A conta costuma ser feita de cabeça. O Nankora já sabe quais sessões foram realizadas e quanto vale cada uma, mas não processa pagamentos ([0007](0007-comprovante-sem-pagamento.md)).

## Decisão

A taxa é só controle do próprio tatuador: vem desligada, o cliente nunca vê, e o Nankora não paga nem cobra.

### Conta

| Modelo | Valor de um período |
|---|---|
| Por dia | valor × dias com ao menos uma sessão realizada; o número de dias pode ser corrigido no pagamento |
| Por mês | valor fixo, com ou sem sessão; o acerto é sempre mensal |
| Porcentagem | % do valor de cada sessão realizada; um projeto com várias sessões divide o orçamento igualmente |

- A semana vai de segunda a domingo; a quinzena, de 1 a 15 e de 16 ao fim do mês. Os dias são os do fuso do estúdio.
- O vencimento é o primeiro dia de acerto **depois** de o período terminar: o dia da semana escolhido, na semana e na quinzena, ou o dia do mês seguinte, no acerto mensal.

### Períodos fechados

Cada período que termina vira uma linha em `studio_fee_charges`, com o lugar, o modelo, o valor e o vencimento que valiam nele. Mudar a taxa fecha antes o que já terminou: **o que foi fechado não muda**. O total em aberto é calculado na leitura, para uma sessão concluída com atraso ainda entrar; marcado como pago, o valor fica congelado. Os períodos são fechados na leitura, antes de qualquer mudança e por uma tarefa no Booking, sempre com a linha da taxa travada.

Desligar para os lembretes e o Início e guarda o histórico. Religar não cobra o intervalo.

### Valor digitado pelo tatuador

A taxa é organização do tatuador: o sistema só aplica o que foi configurado e não decide nada por conta própria. O tatuador pode digitar outro valor em qualquer cobrança, paga ou não, e o valor digitado substitui o calculado. No resumo do mês, a cobrança com valor digitado ou paga conta inteira no mês em que o período termina. Quando uma sessão é marcada como realizada num período já pago, o sistema só avisa; nada é somado.

Decidido em 29/12/2026.

### Lembrete

Opcional. A tarefa publica `StudioFeeReminderDue` N dias antes (de 0 a 7) e no dia do vencimento, a partir das 9h do estúdio, uma vez cada; depois do vencimento, nada. O Notification consulta a cobrança antes de enviar e desiste se ela já foi paga ou a taxa desligada. O evento leva só ids ([0014](0014-dados-pessoais-fora-dos-eventos.md)).

### Dados ([0028](0028-guarda-e-exclusao-de-dados.md))

| Dado | Fica até | Depois |
|---|---|---|
| Configuração, cobranças e anotações da taxa | O tatuador excluir o estúdio | Apagadas |

Não há dado de cliente. A exportação do estúdio leva `studioFee` e `studioFeeCharges`; a exclusão apaga as duas tabelas.

## Consequências

- Uma sessão concluída depois de o período já ter sido pago não entra em outra cobrança: o sistema avisa, e o tatuador decide se muda o valor.
- Trocar o ciclo no meio de um período vale para o que ainda não foi fechado; passar de semana para mês fixo cobra o valor cheio do mês em andamento.
- A conta do mês em "Fica com você" não considera dias corrigidos no pagamento.

## Alternativas

- **Calcular tudo na hora, sem guardar períodos:** mudar o valor mudaria o passado.
- **Guardar o total ao fechar:** uma sessão marcada como realizada com atraso ficaria de fora.
