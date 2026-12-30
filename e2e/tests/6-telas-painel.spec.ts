import type { Page } from '@playwright/test';
import { env, expect, test } from '../support/stack.ts';

// Painel do tatuador: configurar preços. A conferência do comprovante é testada em 15-agenda-telas.
test.use({ baseURL: 'http://nankora.localhost:4200', timezoneId: 'America/Sao_Paulo', locale: 'pt-BR' });

async function signIn(page: Page, user: 'ana' | 'bruno', path = '/painel') {
  await page.goto(path);
  await page.getByRole('link', { name: 'Entrar' }).click();
  await page.locator('#username').fill(user);
  await page.locator('#password').fill(env.DEV_USER_PASSWORD);
  await page.locator('#kc-login').click();
  await page.waitForURL(`http://nankora.localhost:4200${path}`);
}

test.beforeEach(async ({ stack }) => {
  await stack.start('Web');
  await stack.restart('Gateway'); // zera o limite de requisições
});

test.describe('Painel: caminho feliz', () => {
  test('o tatuador muda o preço na tela e o orçamento público usa o novo', async ({ page }, info) => {
    await signIn(page, 'bruno', '/painel/precos');
    await page.getByLabel('Preço por cm²').fill('10');
    await page.getByLabel('Valor mínimo').fill('100');
    await page.getByLabel('Fator colorida').fill('1.5');
    await page.getByLabel('Fator sombreado').fill('1.2');
    await page.getByLabel('cm² por hora').fill('100');
    await page.getByLabel('Margem da faixa').fill('0');
    await page.getByLabel('Braço', { exact: true }).check();
    await page.getByLabel('Fator de Braço').fill('1');
    await page.getByRole('button', { name: 'Salvar preços' }).click();
    await expect(page.getByRole('status')).toContainText('Preços salvos');
    await info.attach('preços salvos', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });

    await page.goto('http://nankora.localhost:4200/pedir/bruno');
    await page.getByLabel('Largura (cm)').fill('10');
    await page.getByLabel('Altura (cm)').fill('10');
    await page.getByRole('group', { name: 'Local do corpo' }).getByRole('button', { name: 'Braço', exact: true }).click();
    await expect(page.getByRole('status')).toContainText(/1\.000 a R\$\s?1\.000/);
  });
});

test.describe('Painel: segurança', () => {
  test('sem sessão, a tela de preços só oferece o login', async ({ page }) => {
    await page.goto('/painel/precos');

    await expect(page.getByRole('link', { name: 'Entrar' })).toBeVisible();
    await expect(page.getByRole('button', { name: 'Salvar preços' })).toHaveCount(0);
  });
});

test.describe('Painel: casos de borda', () => {
  test('preço inválido mostra o erro da API', async ({ page }, info) => {
    await signIn(page, 'bruno', '/painel/precos');
    await page.getByLabel('Preço por cm²').fill('-1');
    await page.getByRole('button', { name: 'Salvar preços' }).click();

    await expect(page.getByRole('alert')).toContainText('Informe um valor');
    await info.attach('preço inválido', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });
  });
});
