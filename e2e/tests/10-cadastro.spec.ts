import type { APIRequestContext, Page } from '@playwright/test';
import { mailpit, uniqueEmail, waitForEmail } from '../support/api.ts';
import { expect, test } from '../support/stack.ts';

// Home, cadastro com confirmação de e-mail, estúdio criado no primeiro acesso e recuperação de senha.
test.use({ baseURL: 'http://localhost:4200', locale: 'pt-BR' });

const password = 'uma-senha-de-teste';
const newEmail = () => uniqueEmail().replace('cliente-', 'novo-');
const slugOf = (email: string) => email.split('@')[0];

/** Só e-mail e nome: a senha é pedida depois que o e-mail é confirmado. */
async function register(page: Page, email: string) {
  await page.goto('/register');
  await page.locator('#email').fill(email);
  await page.locator('#firstName').fill('Rafa');
  await page.locator('[type=submit]').click();
}

async function choosePassword(page: Page, secret = password) {
  await page.locator('#password-new').fill(secret);
  await page.locator('#password-confirm').fill(secret);
  await page.locator('[type=submit]').click();
}

/** O link que o Keycloak mandou para aquele endereço. */
async function linkSentTo(request: APIRequestContext, email: string) {
  const message = await waitForEmail(request, email);
  const full = await (await request.get(`${mailpit}/api/v1/message/${message.ID}`)).json();
  return (full.Text as string).match(/http:\/\/localhost:8080\/\S+/)![0];
}

async function confirmEmail(page: Page, request: APIRequestContext, email: string) {
  await page.goto(await linkSentTo(request, email));
  await choosePassword(page);
  await page.waitForURL('http://localhost:4200/painel');
}

test.beforeEach(async ({ stack }) => {
  await stack.start('Web');
});

test.describe('Cadastro: caminho feliz', () => {
  test('a home apresenta o produto e leva ao cadastro', async ({ page }, info) => {
    await page.goto('/');
    await expect(page.getByRole('heading', { name: 'Sua agenda não é um direct' })).toBeVisible();
    await expect(page.getByText('R$ 99,90')).toBeVisible();
    await expect(page.getByText('15 dias grátis')).toBeVisible();
    await info.attach('home', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });

    await page.getByRole('link', { name: 'Criar conta', exact: true }).click();

    await expect(page.locator('#firstName')).toBeVisible();
    await info.attach('cadastro', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });
  });

  test('cadastrar, confirmar o e-mail e entrar cria um estúdio só', async ({ page, request }, info) => {
    const email = newEmail();
    const creations: number[] = [];
    page.on('response', (r) => {
      if (r.request().method() === 'PUT' && r.url().endsWith('/v1/studio/me')) creations.push(r.status());
    });

    await register(page, email);
    await expect(page.getByRole('heading', { name: 'Verificação de email' })).toBeVisible();
    await info.attach('confirme o e-mail', { body: await page.screenshot(), contentType: 'image/png' });
    await confirmEmail(page, request, email);

    await expect(page.getByText(`${slugOf(email)}.localhost:4200`).first()).toBeVisible();
    await expect(page.getByText('Nenhuma reserva.')).toBeVisible();
    await info.attach('painel novo', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });
    await page.reload();
    await expect(page.getByText('Nenhuma reserva.')).toBeVisible();
    expect(creations).toEqual([201]);
    expect((await request.get(`/v1/public/${slugOf(email)}`)).status()).toBe(200);
  });

  test('quem esqueceu a senha cria outra pelo e-mail e entra', async ({ page, request, browser }) => {
    const email = newEmail();
    await register(page, email);
    await confirmEmail(page, request, email);
    await request.delete(`${mailpit}/api/v1/search?query=${encodeURIComponent(`to:${email}`)}`);

    const other = await (await browser.newContext({ baseURL: 'http://localhost:4200', locale: 'pt-BR' })).newPage();
    await other.goto('/login');
    await other.locator('a[href*="reset-credentials"]').click();
    await other.locator('#username').fill(email);
    await other.locator('[type=submit]').click();
    await other.goto(await linkSentTo(request, email));
    await other.locator('#password-new').fill('outra-senha-de-teste');
    await other.locator('#password-confirm').fill('outra-senha-de-teste');
    await other.locator('[type=submit]').click();

    await other.waitForURL('http://localhost:4200/painel');
    await expect(other.getByText('Nenhuma reserva.')).toBeVisible();
    await other.context().close();
  });
});

test.describe('Cadastro: segurança', () => {
  test('sem confirmar o e-mail não há sessão nem estúdio', async ({ page, request }) => {
    const email = newEmail();
    await register(page, email);
    await waitForEmail(request, email);

    expect((await page.request.get('/bff/user')).status()).toBe(401);
    expect((await request.get(`/v1/public/${slugOf(email)}`)).status()).toBe(404);
  });

  test('sem sessão, criar estúdio responde 401', async ({ request }) => {
    expect((await request.put('/v1/studio/me')).status()).toBe(401);
  });
});

test.describe('Cadastro: casos de borda', () => {
  test('senha curta e e-mail já usado são recusados na tela', async ({ page, request, context }, info) => {
    const email = newEmail();
    await register(page, email);
    await page.goto(await linkSentTo(request, email));
    await choosePassword(page, '123');
    await expect(page.getByText('tamanho mínimo 8')).toBeVisible();
    expect((await page.request.get('/bff/user')).status()).toBe(401);

    await context.clearCookies();
    await register(page, 'ana@nankora.test');
    await expect(page.locator('#email')).toHaveAttribute('aria-invalid', 'true');
    await info.attach('e-mail já usado', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });
  });

  test('termos e privacidade abrem sem login e a home cabe no celular', async ({ page }, info) => {
    await page.setViewportSize({ width: 360, height: 740 });
    await page.goto('/');
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(360);
    await info.attach('home no celular', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });

    await page.getByRole('link', { name: 'Termos de uso' }).click();
    await expect(page.getByRole('heading', { name: 'Termos de uso' })).toBeVisible();
    await page.getByRole('link', { name: 'Privacidade' }).click();
    await expect(page.getByRole('heading', { name: 'Política de privacidade' })).toBeVisible();
  });

  test.fixme('entrar com Google: falta a credencial OAuth', async () => {});
  test.fixme('cliente ainda não tem conta própria: quem se cadastra vira tatuador (etapa 4)', async () => {});
});
