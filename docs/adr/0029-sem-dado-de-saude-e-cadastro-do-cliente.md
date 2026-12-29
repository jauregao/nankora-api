# 0029. Sem dado de saúde; o que se guarda do cliente

- **Status:** Aceito
- **Data:** 2026-12-29

## Contexto

O [0027](0027-sessoes-agenda-e-ficha.md) pôs a ficha de saúde e o termo dentro da plataforma. Na prática, a ficha costuma ser preenchida e assinada em papel no dia da sessão. Guardar dado de saúde, que é dado sensível, traz chave de cifra, controle de acesso e prazo de guarda sem necessidade.

## Decisão

**Saúde**

- O sistema não pede nem guarda informação de saúde. Ficha e termo são em papel, no estúdio.
- Saem a ficha do cliente, a leitura no painel, as rotas, as tabelas `health_records` e `health_accesses` e a chave `Health:Key`.
- Os campos de texto livre (ideia e mensagens) avisam para não escrever informação de saúde.
- Os cuidados antes e depois continuam: são do estúdio, não do cliente.

**Dados do cliente**

| Campo | Obrigatório | Para quê |
|---|---|---|
| Nome civil | Sim | Conferir o nome no comprovante |
| Nome social | Não | Como a pessoa é chamada |
| E-mail (da conta) | Sim | Avisos |
| Número de contato | Sim | O estúdio falar com a pessoa |
| Data de nascimento | Sim | Confirmar a idade |

- Havendo nome social, só ele aparece: telas, e-mails, agenda, faturamento e exportação do tatuador. O nome civil aparece ao tatuador apenas na conferência do comprovante, como "nome no comprovante". O próprio cliente vê os dois.
- A idade é calculada pelo servidor na data do pedido e precisa atingir a idade mínima do estúdio, que é de 18 anos ou mais. Isso substitui a caixa "sou maior de idade". A data informada não é conferida com documento; o estúdio confere na sessão.
- Nada disso vai para evento, log ou assistente ([0014](0014-dados-pessoais-fora-dos-eventos.md)).

Substitui a parte "Ficha de saúde" do 0027. Sessões e agenda continuam valendo.

## Consequências

- O estúdio não vê alergias ou condições antes do dia da sessão.
- O aceite do termo deixa de ficar registrado na plataforma.
- As fichas já gravadas são apagadas pela migração; hoje só há dados fictícios.
- Telefone e data de nascimento são dados novos e seguem os prazos do [0028](0028-guarda-e-exclusao-de-dados.md).

## Alternativas

- **Manter a ficha cifrada:** o estúdio se prepararia antes, mas a plataforma guardaria dado sensível que o papel já resolve.
- **Guardar só a idade:** não dá para conferir depois nem recalcular.
