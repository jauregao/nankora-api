import type { Page } from '@playwright/test';
import { expect, test } from '../support/stack.ts';

// Orçamento antes de ter conta, com a identidade visual, pelo nankora-web.
test.use({ baseURL: 'http://nankora.localhost:4200', timezoneId: 'America/Sao_Paulo', locale: 'pt-BR' });

test.beforeEach(async ({ stack }) => {
  await stack.start('Web');
  await stack.restart('Gateway'); // zera o limite de requisições
});

async function measure(page: Page, width: string, height: string) {
  await page.getByLabel('Largura (cm)').fill(width);
  await page.getByLabel('Altura (cm)').fill(height);
  await page.getByRole('group', { name: 'Local do corpo' }).getByRole('button', { name: 'Braço', exact: true }).click();
}

const price = (page: Page) => page.getByRole('status').filter({ hasText: 'Faixa de preço' });

test.describe('Página pública: caminho feliz', () => {
  test('a faixa aparece sem conta, assim que as medidas estão preenchidas', async ({ page }, info) => {
    await page.goto('/pedir/ana');
    await measure(page, '10', '15');

    await expect(price(page)).toContainText(/R\$\s?[\d.]+(,\d{2})? a R\$\s?[\d.]+(,\d{2})?/);
    await info.attach('faixa de preço', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });
  });

  test('no celular a página cabe na largura, com as fontes servidas pelo próprio site', async ({ page }, info) => {
    const external: string[] = [];
    page.on('request', (request) => {
      if (!new URL(request.url()).hostname.endsWith('localhost')) external.push(request.url());
    });
    await page.setViewportSize({ width: 360, height: 740 });
    await page.goto('/pedir/ana');
    await expect(page.getByRole('button', { name: 'Enviar pedido' })).toBeVisible();

    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(360);
    expect(await page.evaluate(() => document.fonts.ready.then(() => document.fonts.check('32px "Pirata One"')))).toBe(true);
    expect(external).toEqual([]);
    await info.attach('celular', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });
  });
});

test.describe('Página pública: casos de borda', () => {
  test('medida fora do limite mostra o erro, e mudar um campo troca a faixa', async ({ page }, info) => {
    await page.goto('/pedir/ana');
    await measure(page, '500', '10');
    await page.getByRole('button', { name: 'Enviar pedido' }).click();
    await expect(page.getByRole('alert')).toContainText('entre 1 e 100 cm');
    await expect(price(page)).toHaveCount(0);
    await info.attach('medida inválida', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });

    await measure(page, '10', '10');
    await expect(price(page)).toBeVisible();
    await page.getByLabel('Largura (cm)').fill('');
    await expect(price(page)).toHaveCount(0);
  });
});

test.describe('Página pública: falhas', () => {
  test('com o Booking fora do ar, a tela avisa que não carregou', async ({ page, stack }) => {
    await stack.stop('Booking');
    try {
      await page.goto('/pedir/ana');
      await expect(page.getByRole('alert')).toContainText('Não carregou');
    } finally {
      await stack.start('Booking');
    }
  });
});
