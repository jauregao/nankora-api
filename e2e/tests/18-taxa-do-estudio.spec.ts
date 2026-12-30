import type { Page } from '@playwright/test';
import { anaTenant, csrf, newClient, reserve, review, sql } from '../support/agenda.ts';
import { env, expect, test } from '../support/stack.ts';

// Taxa do estúdio (ADR 0030). O lembrete por e-mail e as contas de cada modelo são cobertos pelos testes .NET.
const browserOptions = { baseURL: 'http://nankora.localhost:4200', locale: 'pt-BR', timezoneId: 'America/Sao_Paulo' };
test.use(browserOptions);

test.beforeEach(async ({ stack }) => {
  await stack.start('Web');
  await stack.restart('Gateway'); // zera o limite de requisições
});

/** A taxa fica só neste teste: ligada, ela muda o Início que os outros olham. */
const clear = () =>
  sql(`DELETE FROM studio_fee_charges WHERE tenant_id = '${anaTenant}'; DELETE FROM studio_fees WHERE tenant_id = '${anaTenant}';`);

async function signIn(page: Page) {
  await page.goto('/painel');
  await page.getByRole('link', { name: 'Entrar' }).click();
  await page.locator('#username').fill('ana');
  await page.locator('#password').fill(env.DEV_USER_PASSWORD);
  await page.locator('#kc-login').click();
  await page.waitForURL('http://nankora.localhost:4200/painel');
}

test.describe('Taxa do estúdio: caminho feliz', () => {
  test.afterEach(async () => {
    // Só quando o teste chegou a criar as tabelas.
    try {
      clear();
    } catch {
      // Sem as tabelas não há o que limpar.
    }
  });

  test('ligar, pagar, desfazer e desligar', async ({ page, browser }, info) => {
    test.setTimeout(240_000);
    const shot = async (name: string) =>
      info.attach(name, { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });
    await signIn(page);
    clear();

    // Desligada é o padrão, sem nenhum valor na tela.
    await page.goto('/painel/faturamento/taxa');
    await expect(page.getByRole('heading', { name: 'Você paga taxa a um estúdio?' })).toBeVisible();
    await shot('taxa desligada');
    await page.getByRole('link', { name: 'Configurar taxa' }).click();
    await page.getByRole('switch', { name: 'Eu pago taxa ao estúdio' }).check();
    await page.getByLabel('Onde você tatua').fill('Galpão 9');
    await page.getByLabel('Porcentagem de cada tattoo').fill('30%');
    await page.getByRole('button', { name: 'Salvar taxa' }).click();
    await expect(page.getByRole('status')).toHaveText('Salvo.');
    await shot('configuração');
    await page.goto('/painel/faturamento/taxa');
    await expect(page.getByRole('heading', { name: 'Tudo acertado' })).toBeVisible();

    // Uma sessão realizada na semana passada fecha a primeira cobrança.
    const client = await newClient(browser);
    const { bookingId } = await reserve(client, page);
    expect((await review(page, bookingId, 'approve')).status()).toBe(200);
    const past = `now() - interval '7 days' - interval '${Math.floor(Math.random() * 3600)} seconds'`;
    sql(`UPDATE bookings SET starts_at = ${past}, ends_at = ${past} + interval '1 hour',
      blocked_until = ${past} + interval '1 hour' WHERE id = '${bookingId}'`);
    expect((await page.request.post(`/v1/studio/sessions/${bookingId}/complete`, { headers: csrf })).status()).toBe(204);
    sql(`UPDATE studio_fees SET charge_from = date_trunc('week', (${past}) AT TIME ZONE 'America/Sao_Paulo')::date
      WHERE tenant_id = '${anaTenant}'`);

    await page.reload();
    await expect(page.getByText('A pagar ao Galpão 9')).toBeVisible();
    await shot('cobrança em aberto');
    await page.goto('/painel');
    await expect(page.getByText(/Taxa do Galpão 9 (vence|atrasada)/)).toBeVisible();
    await expect(page.getByText('Fica com você')).toBeVisible();
    await shot('início com a taxa');

    await page.getByRole('button', { name: 'Marcar como pago' }).click();
    const dialog = page.getByRole('dialog');
    await dialog.getByLabel('Anotação (opcional)').fill('Pix');
    await shot('marcar como pago');
    await dialog.getByRole('button', { name: 'Marcar como pago' }).click();
    await expect(page.getByText(/Taxa do Galpão 9 (vence|atrasada)/)).toHaveCount(0);

    await page.goto('/painel/faturamento/taxa');
    await page.getByRole('button', { name: 'Ver histórico' }).click();
    await expect(page.getByText(/pago em/)).toBeVisible();
    await page.getByRole('button', { name: 'Desfazer' }).click();
    await expect(page.getByRole('button', { name: 'Marcar como pago' }).first()).toBeVisible();

    // O valor digitado substitui o calculado, e dá para voltar.
    await page.getByRole('button', { name: 'Mudar valor' }).first().click();
    await page.getByRole('dialog').getByLabel('Valor (R$)').fill('99,90');
    await shot('mudar valor');
    await page.getByRole('dialog').getByRole('button', { name: 'Salvar valor' }).click();
    await expect(page.getByText(/valor digitado por você/)).toBeVisible();
    await expect(page.getByRole('listitem').getByText('R$ 99,90')).toBeVisible();
    await shot('valor digitado');
    await page.getByRole('button', { name: 'Mudar valor' }).first().click();
    await page.getByRole('dialog').getByRole('button', { name: 'Voltar ao valor calculado' }).click();
    await expect(page.getByText(/valor digitado por você/)).toHaveCount(0);
    await page.setViewportSize({ width: 390, height: 844 });
    await shot('acertos no celular');
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(390);

    // O cliente não vê nada da taxa.
    expect(await (await client.page.request.get('/v1/public/ana')).text()).not.toContain('Galpão');
    expect((await client.page.request.get('/v1/studio/fee/statement')).status()).toBe(403);

    await page.goto('/painel/configuracoes/taxa');
    await page.getByRole('switch', { name: 'Eu pago taxa ao estúdio' }).click();
    await shot('desligar');
    await page.getByRole('dialog').getByRole('button', { name: 'Desligar' }).click();
    await expect(page.getByRole('status')).toHaveText('Salvo.');
    await page.goto('/painel');
    await expect(page.getByRole('heading', { name: /Oi,/ })).toBeVisible();
    await expect(page.getByText(/Galpão 9/)).toHaveCount(0);
  });
});
