import type { Browser } from '@playwright/test';
import { confirmEmail, createStudio, newEmail, register, slugOf } from '../support/cadastro.ts';
import { env, expect, test } from '../support/stack.ts';

// Piloto por convite (ADR 0023): quem não foi convidado não entra; a administração libera e revoga.
test.use({ baseURL: 'http://localhost:4200', locale: 'pt-BR' });

test.beforeEach(async ({ stack }) => {
  await stack.start('Web');
});

async function adminPage(browser: Browser) {
  const page = await (await browser.newContext({ baseURL: 'http://localhost:4200', locale: 'pt-BR' })).newPage();
  await page.goto('/admin');
  await page.getByRole('link', { name: 'Entrar' }).click();
  await page.locator('#username').fill('admin');
  await page.locator('#password').fill(env.DEV_USER_PASSWORD);
  await page.locator('#kc-login').click();
  await expect(page.getByRole('heading', { name: 'Piloto' })).toBeVisible();
  return page;
}

test.describe('Piloto: caminho feliz', () => {
  test('sem convite não entra; liberado entra; revogado perde o acesso', async ({ page, request, browser }, info) => {
    const email = newEmail();
    await register(page, email, { invited: false });
    await confirmEmail(page, request, email);
    await createStudio(page);
    await expect(page.getByRole('heading', { name: 'Piloto fechado' })).toBeVisible();
    await info.attach('piloto fechado', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });

    const admin = await adminPage(browser);
    const row = admin.getByRole('row').filter({ hasText: email });
    await expect(row).toContainText('Pediu acesso');
    await row.getByRole('button', { name: 'Liberar' }).click();
    await expect(row).toContainText('Liberado');
    await info.attach('administração', { body: await admin.screenshot({ fullPage: true }), contentType: 'image/png' });

    await page.reload();
    await createStudio(page);
    await expect(page.getByRole('heading', { name: 'Seu estúdio' })).toBeVisible();
    await admin.reload();
    await expect(row).toContainText(slugOf(email));

    await row.getByRole('button', { name: 'Revogar' }).click();
    await expect(row).toContainText('Revogado');
    await page.reload();
    await createStudio(page);
    await expect(page.getByRole('heading', { name: 'Piloto fechado' })).toBeVisible();
    await admin.context().close();
  });
});

test.describe('Piloto: segurança', () => {
  test('tatuador não administra o piloto', async ({ page, request }) => {
    const email = newEmail();
    await register(page, email);
    await confirmEmail(page, request, email);

    expect((await page.request.get('/v1/admin/pilot')).status()).toBe(403);
    await page.goto('/admin');
    await expect(page.getByRole('heading', { name: 'Sem acesso' })).toBeVisible();
  });

  test('sem sessão, a administração responde 401', async ({ request }) => {
    expect((await request.get('/v1/admin/pilot')).status()).toBe(401);
  });
});
