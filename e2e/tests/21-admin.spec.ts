import { adminPage } from '../support/admin.ts';
import { confirmEmail, createStudio, newEmail, register, slugOf } from '../support/cadastro.ts';
import { expect, test } from '../support/stack.ts';

// Área admin (ADR 0033): entrar com o segundo fator, achar o tatuador, suspender, reativar e conferir a auditoria.
test.use({ baseURL: 'http://localhost:4200', locale: 'pt-BR' });

test.beforeEach(async ({ stack }) => {
  test.setTimeout(150_000);
  await stack.start('Web');
});

test.describe('Área admin: caminho feliz', () => {
  test('suspende e reativa um estúdio, e tudo fica na auditoria', async ({ page, request, browser }, info) => {
    const email = newEmail();
    const slug = slugOf(email);
    await register(page, email);
    await confirmEmail(page, request, email);
    await createStudio(page);
    await expect(page.getByRole('heading', { name: 'Seu estúdio' })).toBeVisible();

    const admin = await adminPage(browser);
    await admin.getByRole('link', { name: 'Tatuadores' }).first().click();
    await admin.getByRole('searchbox').fill(email);
    await admin.getByRole('searchbox').press('Enter');
    await admin.getByRole('row').filter({ hasText: slug }).getByRole('link').click();
    await info.attach('detalhe do tatuador', { body: await admin.screenshot({ fullPage: true }), contentType: 'image/png' });

    await admin.getByRole('button', { name: 'Suspender estúdio' }).click();
    const sheet = admin.locator('app-sheet');
    await sheet.getByRole('textbox', { name: /Motivo/ }).fill('Teste de suspensão');
    await sheet.getByRole('textbox', { name: /para confirmar/ }).fill(slug);
    await sheet.getByRole('button', { name: 'Suspender estúdio' }).click();
    await expect(sheet.getByRole('heading', { name: 'Estúdio suspenso' })).toBeVisible();
    await sheet.getByRole('button', { name: 'Fechar' }).click();

    await page.goto('/painel');
    await expect(page.getByRole('heading', { name: 'Seu estúdio está suspenso' })).toBeVisible();
    await expect(page.getByText('Teste de suspensão')).toHaveCount(0);
    await info.attach('painel suspenso', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });
    const offline = await request.get(`/v1/public/${slug}`);
    expect((await offline.json()).type).toBe('urn:nankora:studio-offline');

    // O HTML montado no servidor, sem JavaScript, também já vem fora do ar.
    const visitor = await browser.newContext({ javaScriptEnabled: false, locale: 'pt-BR' });
    const publicPage = await visitor.newPage();
    const served = await publicPage.goto(`http://${slug}.localhost:4200/`);
    expect(served!.status()).toBe(404);
    await expect(publicPage.getByRole('heading', { name: 'Esta página está fora do ar' })).toBeVisible();
    await visitor.close();

    await admin.getByRole('button', { name: 'Reativar estúdio' }).click();
    await sheet.getByRole('textbox', { name: /Motivo/ }).fill('Teste concluído');
    await sheet.getByRole('button', { name: 'Reativar estúdio' }).click();
    await expect(sheet.getByRole('heading', { name: 'Estúdio reativado' })).toBeVisible();
    await sheet.getByRole('link', { name: 'Ver na auditoria' }).click();

    await expect(admin.getByRole('row').filter({ hasText: 'Teste de suspensão' })).toContainText('Suspendeu o estúdio');
    await expect(admin.getByRole('row').filter({ hasText: 'Teste concluído' })).toContainText('Reativou o estúdio');
    await info.attach('auditoria', { body: await admin.screenshot({ fullPage: true }), contentType: 'image/png' });

    await page.reload();
    await expect(page.getByRole('heading', { name: 'Seu estúdio está suspenso' })).toHaveCount(0);
    await admin.context().close();
  });
});

test.describe('Área admin: segurança', () => {
  test('a sessão do site não abre a área, e sem sessão admin a API responde 401', async ({ page, request }) => {
    const email = newEmail();
    await register(page, email);
    await confirmEmail(page, request, email);

    expect((await page.request.get('/v1/admin/overview')).status()).toBe(401);
    expect((await request.get('/v1/admin/studios')).status()).toBe(401);
    await page.goto('/admin');
    await expect(page.getByRole('heading', { name: 'Entrar' })).toBeVisible();
  });
});
