# 0019. Rascunho solto, publicação conferida

- **Status:** Aceito
- **Data:** 2026-12-28

## Contexto

O tatuador preenche muita coisa antes de abrir a página: perfil, preços, chave Pix, agenda, cuidados e políticas. Ele precisa parar no meio e voltar, e nada incompleto pode chegar ao cliente.

## Decisão

- O rascunho é um documento `jsonb` por estúdio (`studio_onboarding`), que aceita qualquer coisa incompleta.
- Só o envio confere tudo. Na mesma transação ele preenche o estúdio (`tenants`), a tabela de preços e `studio_settings`, e grava `published_at`.
- Sem `published_at`, as rotas públicas respondem `404` e o painel mostra o formulário.
- O endereço é escolhido no formulário e não muda depois de publicado; um gatilho no banco impede.
- As duas tabelas novas têm Row-Level Security: há chave Pix. Ela não vai para log nem para rota pública.
- Os estúdios que já existiam ficam publicados pela migração.

## Consequências

- Mudar um campo do formulário não pede migração.
- Agenda, sinal e textos ficam em `jsonb` até a etapa que os usar (4) decidir se viram colunas.
- O prazo do sinal é guardado, mas não é usado: o comprovante vai junto com a escolha do horário (ADR 0026).
- Editar depois de publicar fica para as configurações (etapa 5); até lá, só perfil e preços.
- Foto ou logo fica para a etapa das mídias (6).
