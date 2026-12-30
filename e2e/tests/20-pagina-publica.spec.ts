import type { Page } from '@playwright/test';
import { env, expect, test } from '../support/stack.ts';

// Página pública montada no servidor (busca e prévia de link) e o tema do estúdio na tela de pedido.
test.use({ baseURL: 'http://nankora.localhost:4200', timezoneId: 'America/Sao_Paulo', locale: 'pt-BR' });

const ana = 'http://ana.nankora.localhost:4200';
const csrf = { 'X-CSRF': '1' };

async function signIn(page: Page) {
  await page.goto('/painel');
  await page.getByRole('link', { name: 'Entrar' }).click();
  await page.locator('#username').fill('ana');
  await page.locator('#password').fill(env.DEV_USER_PASSWORD);
  await page.locator('#kc-login').click();
  await page.waitForURL('http://nankora.localhost:4200/painel');
  await expect(page.getByRole('link', { name: 'Sair' })).toBeVisible();
}

test.beforeEach(async ({ stack }) => {
  await stack.start('Web');
  await stack.restart('Gateway'); // zera o limite de requisições
});

test.describe('Página do tatuador montada no servidor', () => {
  test('o conteúdo, o título e a prévia do link chegam sem JavaScript', async ({ browser }, info) => {
    const context = await browser.newContext({ javaScriptEnabled: false, locale: 'pt-BR' });
    const page = await context.newPage();
    const response = await page.goto(`${ana}/`);

    expect(response!.status()).toBe(200);
    const name = (await page.locator('app-studio-view header b').textContent())!.trim();
    expect(name).not.toBe('');
    await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
    await expect(page).toHaveTitle(new RegExp(name.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')));
    await expect(page.locator('meta[name="description"]')).toHaveAttribute('content', /.+/);
    await expect(page.locator('meta[property="og:title"]')).toHaveAttribute('content', /.+/);
    await expect(page.locator('meta[property="og:url"]')).toHaveAttribute('content', `${ana}/`);
    await info.attach('sem JavaScript', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });
    await context.close();
  });

  test('a foto publicada vira a imagem da prévia', async ({ browser }) => {
    const studio = await (await browser.newContext({ baseURL: 'http://nankora.localhost:4200', locale: 'pt-BR' })).newPage();
    await signIn(studio);
    const canvas = await studio.context().newPage();
    await canvas.setViewportSize({ width: 320, height: 320 });
    await canvas.setContent('<body style="margin:0;background:#e8e1d3"></body>');
    const buffer = await canvas.screenshot();
    await canvas.close();
    const added = await studio.request.post('/v1/studio/showcase', {
      headers: csrf,
      multipart: { kind: 'gallery', authorized: 'true', photo: { name: 'foto.png', mimeType: 'image/png', buffer } },
    });
    expect(added.status()).toBe(200);
    const { id } = await added.json();

    try {
      const page = await (await browser.newContext({ javaScriptEnabled: false })).newPage();
      await page.goto(`${ana}/`);
      const image = page.locator('meta[property="og:image"]');
      await expect(image).toHaveAttribute('content', /^http:\/\/ana\.nankora.localhost:4200\/v1\/public\/ana\/showcase\/.+\/photo$/);
      expect((await studio.request.get((await image.getAttribute('content'))!.replace(ana, ''))).status()).toBe(200);
    } finally {
      await studio.request.delete(`/v1/studio/showcase/${id}`, { headers: csrf });
    }
  });

  test('com o chat desligado, o HTML do servidor já vem sem a conversa', async ({ browser }) => {
    const studio = await (await browser.newContext({ baseURL: 'http://nankora.localhost:4200', locale: 'pt-BR' })).newPage();
    await signIn(studio);
    const before = await (await studio.request.get('/v1/studio/preferences')).json();
    const save = async (data: object) =>
      expect((await studio.request.put('/v1/studio/preferences', { headers: csrf, data })).status()).toBe(200);

    await save({ ...before, chatEnabled: false });
    try {
      const page = await (await browser.newContext({ javaScriptEnabled: false })).newPage();
      await page.goto(`${ana}/`);

      await expect(page.getByRole('link', { name: 'Pedir orçamento' }).first()).toBeVisible();
      await expect(page.getByRole('link', { name: 'Conversar sobre a ideia' })).toHaveCount(0);
    } finally {
      await save(before);
    }
  });

  test('estúdio que não existe responde 404', async ({ page }) => {
    const response = await page.goto('http://ninguem.nankora.localhost:4200/');

    expect(response!.status()).toBe(404);
    await expect(page.getByRole('heading', { name: 'Este estúdio não existe' })).toBeVisible();
  });

  test('o navegador assume a página sem buscar o estúdio de novo e sem erro', async ({ page }) => {
    const errors: string[] = [];
    const reads: string[] = [];
    page.on('pageerror', (error) => errors.push(error.message));
    page.on('console', (message) => /NG0\d+/.test(message.text()) && errors.push(message.text()));
    page.on('request', (request) => {
      if (new URL(request.url()).pathname === '/v1/public/ana') reads.push(request.url());
    });

    await page.goto(`${ana}/`);
    await page.getByRole('link', { name: 'Pedir orçamento' }).first().click();

    await page.waitForURL(`${ana}/pedir/ana`);
    await expect(page.getByRole('button', { name: 'Enviar pedido' })).toBeVisible();
    // A única leitura do navegador é a da tela de pedido: a da página veio pronta do servidor.
    expect(reads).toEqual([`${ana}/v1/public/ana`]);
    expect(errors).toEqual([]);
  });
});

test.describe('Tema do estúdio na tela de pedido', () => {
  test('cores e fonte publicadas valem no formulário', async ({ browser }, info) => {
    const studio = await (await browser.newContext({ baseURL: 'http://nankora.localhost:4200', locale: 'pt-BR' })).newPage();
    await signIn(studio);
    const { published } = await (await studio.request.get('/v1/studio/page')).json();
    const publish = async (config: object) => {
      expect((await studio.request.put('/v1/studio/page', { headers: csrf, data: config })).status()).toBe(200);
      expect((await studio.request.post('/v1/studio/page/publish', { headers: csrf })).status()).toBe(200);
    };

    await publish({
      ...published,
      font: 'classica',
      colors: { background: '#f4efe6', text: '#1a1614', accent: '#1d5c4a' },
    });
    try {
      const page = await (await browser.newContext({ locale: 'pt-BR' })).newPage();
      await page.goto('http://nankora.localhost:4200/pedir/ana');
      const heading = page.getByRole('heading', { name: 'Pedir orçamento' });

      await expect(page.locator('app-public-layout')).toHaveCSS('background-color', 'rgb(244, 239, 230)');
      await expect(heading).toHaveCSS('color', 'rgb(26, 22, 20)');
      await expect(heading).toHaveCSS('font-family', /Georgia/);
      await expect(page.getByRole('button', { name: 'Enviar pedido' })).toHaveCSS('background-color', 'rgb(29, 92, 74)');
      await info.attach('pedido com o tema', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });
    } finally {
      await publish(published);
    }
  });
});
