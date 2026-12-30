import type { Page } from '@playwright/test';
import { createOrder, newClient } from '../support/agenda.ts';
import { env, expect, test } from '../support/stack.ts';

// Baixar, apagar e excluir (ADR 0028). Os prazos e a exclusão do estúdio são cobertos pelos testes .NET.
const browserOptions = { baseURL: 'http://nankora.localhost:4200', locale: 'pt-BR', timezoneId: 'America/Sao_Paulo' };
test.use(browserOptions);

test.beforeEach(async ({ stack }) => {
  await stack.start('Web');
  await stack.restart('Gateway'); // zera o limite de requisições
});

async function signIn(page: Page) {
  await page.goto('/painel');
  await page.getByRole('link', { name: 'Entrar' }).click();
  await page.locator('#username').fill('ana');
  await page.locator('#password').fill(env.DEV_USER_PASSWORD);
  await page.locator('#kc-login').click();
  await page.waitForURL('http://nankora.localhost:4200/painel');
}

/** O nome do arquivo que o link baixa, e se ele é mesmo um zip. */
async function download(page: Page, link: string) {
  const [file] = await Promise.all([page.waitForEvent('download'), page.getByRole('link', { name: link }).click()]);
  const chunks: Buffer[] = [];
  for await (const chunk of await file.createReadStream()) chunks.push(chunk as Buffer);
  expect(Buffer.concat(chunks).subarray(0, 2).toString()).toBe('PK');
  return file.suggestedFilename();
}

test.describe('Dados e conta: caminho feliz', () => {
  test('o cliente baixa o arquivo, apaga tudo e o estúdio deixa de ver quem era', async ({ browser }, info) => {
    test.setTimeout(180_000);
    const client = await newClient(browser);
    const name = `Rita ${Date.now()}`;
    const order = await (await createOrder(client, {}, { clientName: name })).json();
    const page = client.page;

    await page.goto('http://nankora.localhost:4200/meus-pedidos');
    await page.getByRole('link', { name: 'Meus dados: baixar ou apagar' }).click();
    expect(await download(page, 'Baixar meus dados')).toBe('nankora-meus-dados.zip');
    await info.attach('meus dados', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });

    await page.getByRole('button', { name: 'Apagar meus dados' }).click();
    const dialog = page.getByRole('dialog');
    await expect(dialog.getByRole('button', { name: 'Apagar meus dados' })).toBeDisabled();
    await dialog.getByLabel('Digite APAGAR para confirmar').fill('APAGAR');
    await info.attach('confirmação', { body: await page.screenshot(), contentType: 'image/png' });
    await dialog.getByRole('button', { name: 'Apagar meus dados' }).click();
    // A conta deixou de existir: a sessão termina e o site volta para a home.
    await page.waitForURL('http://nankora.localhost:4200/');

    const studio = await (await browser.newContext(browserOptions)).newPage();
    await signIn(studio);
    const seen = await (await studio.request.get(`/v1/studio/orders/${order.id}`)).json();
    expect([seen.clientName, seen.clientEmail, seen.idea]).toEqual(['Cliente removido', '', '']);
  });

  test('o tatuador baixa os dados e a exclusão pede o nome do estúdio', async ({ page }, info) => {
    await signIn(page);
    await page.goto('/painel/configuracoes');
    expect(await download(page, 'Exportar meus dados')).toBe('nankora-estudio.zip');

    await page.getByRole('button', { name: 'Excluir meu estúdio' }).click();
    const dialog = page.getByRole('dialog');
    await dialog.getByRole('textbox').fill('outro nome');
    await expect(dialog.getByRole('button', { name: 'Excluir meu estúdio' })).toBeDisabled();
    await info.attach('excluir estúdio', { body: await page.screenshot(), contentType: 'image/png' });
    await dialog.getByRole('button', { name: 'Voltar' }).click();
    await expect(dialog).toHaveCount(0);
  });
});
