import { createOrder } from '../support/agenda.ts';
import { fillSignup, linkSentTo, newEmail } from '../support/cadastro.ts';
import { env, expect, test } from '../support/stack.ts';

const main = 'http://nankora.localhost:4200';
const ana = 'http://ana.nankora.localhost:4200';
const bruno = 'http://bruno.nankora.localhost:4200';

test.use({ baseURL: main, locale: 'pt-BR' });

test.describe('Cliente na página do estúdio', () => {
  test('uma conta vale em todos os endereços, cada estúdio mostra só o dele e a saída encerra todos', async ({ page, request }, info) => {
    const email = newEmail();
    await page.goto(`${ana}/meus-pedidos`);
    await page.getByRole('link', { name: 'Criar conta' }).click();
    await fillSignup(page, email, 'Caio');
    await expect(page.getByRole('heading', { name: 'Confirme seu e-mail' })).toBeVisible();
    await page.goto(await linkSentTo(request, email));
    await page.waitForURL(`${ana}/meus-pedidos`);

    const idea = `Coruja ${email.slice(0, 14)}`;
    expect((await createOrder({ page, email }, {}, { idea })).status()).toBe(201);
    await page.reload();
    await expect(page.getByText('Só os seus pedidos com')).toBeVisible();
    await expect(page.getByRole('link', { name: new RegExp(idea) })).toBeVisible();
    await info.attach('pedidos no estúdio', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });

    await page.goto(`${ana}/`);
    await expect(page.getByRole('link', { name: 'Meus pedidos' })).toBeVisible();

    await page.goto(`${bruno}/meus-pedidos`);
    await expect(page.getByRole('heading', { name: 'Nenhum pedido aqui' })).toBeVisible();
    await expect(page.getByText(idea)).toHaveCount(0);

    await page.getByRole('link', { name: 'Ver pedidos de todos os estúdios' }).click();
    await page.waitForURL(`${main}/meus-pedidos`);
    await expect(page.getByRole('link', { name: new RegExp(idea) })).toBeVisible();

    await page.goto(`${bruno}/meus-pedidos`);
    await page.getByRole('link', { name: 'Sair' }).click();
    await page.waitForURL(`${bruno}/`);
    await page.goto(`${ana}/meus-pedidos`);
    await expect(page.getByRole('link', { name: 'Já tenho conta: entrar' })).toBeVisible();
  });
});

test.describe('Entrada do tatuador', () => {
  test('leva ao painel, e sair volta para ela', async ({ page }, info) => {
    await page.goto('/');
    await page.getByRole('link', { name: 'Entrar' }).first().click();
    await expect(page.getByRole('heading', { name: 'Área do tatuador' })).toBeVisible();
    await info.attach('entrada do tatuador', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });

    await page.getByRole('link', { name: 'Entrar no painel' }).click();
    await page.locator('#username').fill('ana');
    await page.locator('#password').fill(env.DEV_USER_PASSWORD);
    await page.locator('#kc-login').click();
    await page.waitForURL(`${main}/painel`);

    await page.getByRole('link', { name: 'Sair' }).first().click();
    await page.waitForURL(`${main}/tatuador`);
  });
});
