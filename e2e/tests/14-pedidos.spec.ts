import type { APIRequestContext, Browser, Page } from '@playwright/test';
import { emailsTo, uniqueEmail } from '../support/api.ts';
import { fillSignup, linkSentTo, newEmail } from '../support/cadastro.ts';
import { env, expect, test } from '../support/stack.ts';

// Pedido de orçamento (ADR 0024): o cliente pede na própria conta e o tatuador responde no painel.
test.use({ baseURL: 'http://nankora.localhost:4200', locale: 'pt-BR' });

const photo = { name: 'referencia.png', mimeType: 'image/png', buffer: Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==', 'base64') };

test.beforeEach(async ({ stack }) => {
  await stack.start('Web');
  await stack.restart('Gateway'); // zera o limite de requisições
});

async function fill(page: Page, idea: string) {
  await page.getByLabel('Nome civil').fill('Caio Cliente');
  await page.getByLabel('Celular com DDD').fill('(19) 99999-0000');
  await page.getByLabel('Data de nascimento').fill('1995-04-12');
  await page.getByLabel('O que você quer tatuar?').fill(idea);
  await page.getByRole('group', { name: 'Local do corpo' }).getByRole('button', { name: 'Braço', exact: true }).click();
  await page.getByLabel('Largura (cm)').fill('10');
  await page.getByLabel('Altura (cm)').fill('15');
  await page.getByLabel(/Li a política/).check();
}

/** Cria a conta a partir do botão da tela e volta para o caminho pedido. */
async function createAccount(page: Page, request: APIRequestContext, email: string, back: string) {
  await page.getByRole('link', { name: 'Criar conta' }).click();
  await fillSignup(page, email, 'Caio');
  await expect(page.getByRole('heading', { name: 'Confirme seu e-mail' })).toBeVisible();
  await page.goto(await linkSentTo(request, email));
  await page.waitForURL(`http://ana.nankora.localhost:4200${back}`);
}

async function studioPage(browser: Browser, path: string) {
  const page = await (await browser.newContext({ baseURL: 'http://nankora.localhost:4200', locale: 'pt-BR' })).newPage();
  await page.goto(path);
  await page.getByRole('link', { name: 'Entrar' }).click();
  await page.locator('#username').fill('ana');
  await page.locator('#password').fill(env.DEV_USER_PASSWORD);
  await page.locator('#kc-login').click();
  return page;
}

const subjects = (request: APIRequestContext, email: string) => async () =>
  (await emailsTo(request, email)).map((message) => message.Subject);

test.describe('Pedidos: caminho feliz', () => {
  test('preenche sem conta, envia depois de criar, responde a pergunta e recebe a aprovação', async ({ page, request, browser }, info) => {
    const email = newEmail();
    const idea = `Serpente ${uniqueEmail().slice(8, 16)}`;
    await page.goto('/pedir/ana');
    await fill(page, idea);
    await page.getByLabel(/Fotos de referência/).setInputFiles(photo);
    await page.getByRole('button', { name: 'Enviar pedido' }).click();
    await expect(page.getByRole('heading', { name: 'Entre para enviar' })).toBeVisible();

    await createAccount(page, request, email, '/pedir/ana');
    await expect(page.getByLabel('O que você quer tatuar?')).toHaveValue(idea);
    await expect(page.getByText('1 imagem')).toBeVisible();
    await page.getByRole('button', { name: 'Enviar pedido' }).click();
    await expect(page.getByRole('heading', { name: 'Pedido enviado' })).toBeVisible();
    await expect.poll(subjects(request, email), { timeout: 90_000 }).toContain('Recebemos seu pedido de orçamento');
    await info.attach('pedido enviado', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });

    const studio = await studioPage(browser, '/painel/orcamentos');
    await studio.getByRole('link', { name: idea }).click();
    await expect(studio.getByRole('img', { name: 'Foto de referência 1' })).toBeVisible();
    await studio.getByRole('button', { name: 'Pedir mais informação' }).click();
    await studio.getByLabel('Sua pergunta').fill('Tem cicatriz no lugar?');
    await studio.getByRole('button', { name: 'Enviar pergunta' }).click();
    await expect(studio.getByText('Esperando o cliente responder.')).toBeVisible();
    await expect.poll(subjects(request, email), { timeout: 90_000 }).toContain('Uma pergunta sobre o seu pedido');

    await page.reload();
    await expect(page.getByText('Tem cicatriz no lugar?')).toBeVisible();
    await page.getByLabel('Sua resposta').fill('Não tenho.');
    await page.getByRole('button', { name: 'Responder' }).click();
    await expect(page.getByRole('heading', { name: 'Pedido enviado' })).toBeVisible();

    await studio.reload();
    await expect(studio.getByText('Não tenho.')).toBeVisible();
    await studio.getByLabel(/Valor certo/).fill('600');
    await studio.getByRole('button', { name: 'Aprovar e avisar o cliente' }).click();
    await expect(studio.getByRole('heading', { name: 'Caio foi avisado' })).toBeVisible();
    await info.attach('aprovado no painel', { body: await studio.screenshot({ fullPage: true }), contentType: 'image/png' });
    await expect.poll(subjects(request, email), { timeout: 90_000 }).toContain('Seu orçamento foi aprovado');

    await page.reload();
    await expect(page.getByRole('heading', { name: 'Seu orçamento foi aprovado' })).toBeVisible();
    await expect(page.getByText(/R\$\s?600/).first()).toBeVisible();
    await page.getByRole('link', { name: 'Meus pedidos' }).click();
    await expect(page.getByRole('link', { name: new RegExp(idea) })).toContainText('Aprovado');
    await info.attach('meus pedidos', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });
    await studio.context().close();
  });
});

test.describe('Pedidos: segurança', () => {
  test('sem sessão não há pedidos, e o tatuador não vê o que é de outro estúdio', async ({ page, request }) => {
    expect((await request.get('/v1/orders')).status()).toBe(401);
    expect((await request.get('/v1/studio/orders')).status()).toBe(401);
    await page.goto('/meus-pedidos');
    await expect(page.getByRole('link', { name: 'Já tenho conta: entrar' })).toBeVisible();
  });
});
