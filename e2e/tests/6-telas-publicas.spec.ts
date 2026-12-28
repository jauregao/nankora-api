import type { Page } from '@playwright/test';
import { payload, uniqueEmail } from '../support/api.ts';
import { expect, test } from '../support/stack.ts';

// Página pública com a identidade visual: orçamento e reserva, pelo nankora-web.
test.use({ baseURL: 'http://ana.localhost:4200', timezoneId: 'America/Sao_Paulo', locale: 'pt-BR' });

test.beforeEach(async ({ stack }) => {
  await stack.start('Web');
  await stack.restart('Gateway'); // zera o limite de requisições
});

async function quote(page: Page, width: string, height: string) {
  await page.getByLabel('Largura (cm)').fill(width);
  await page.getByLabel('Altura (cm)').fill(height);
  await page.getByLabel('Parte do corpo').selectOption('braco');
  await page.getByRole('button', { name: 'Calcular orçamento' }).click();
}

const price = (page: Page) => page.getByRole('status').filter({ hasText: 'Tempo estimado' });

test.describe('Página pública: caminho feliz', () => {
  test('o cliente calcula o orçamento e reserva com a duração estimada', async ({ page }, info) => {
    await page.goto('/');
    await quote(page, '10', '15');

    await expect(price(page)).toContainText(/R\$\s?[\d.]+,\d{2} a R\$\s?[\d.]+,\d{2}/);
    await expect(page.getByLabel('Duração em horas')).not.toHaveValue('2');
    await info.attach('orçamento calculado', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });

    await page.getByLabel('Nome').fill('Cliente Orçamento');
    await page.getByLabel('E-mail').fill(uniqueEmail());
    await page.getByLabel('Início').fill(payload().startsAt.slice(0, 16));
    await page.getByRole('button', { name: 'Reservar' }).click();
    await expect(page.getByRole('status').filter({ hasText: 'Pedido registrado' })).toBeVisible();
  });

  test('no celular a página cabe na largura, com as fontes servidas pelo próprio site', async ({ page }, info) => {
    const external: string[] = [];
    page.on('request', (request) => {
      if (!new URL(request.url()).hostname.endsWith('localhost')) external.push(request.url());
    });
    await page.setViewportSize({ width: 360, height: 740 });
    await page.goto('/');
    await expect(page.getByRole('button', { name: 'Calcular orçamento' })).toBeVisible();

    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(360);
    expect(await page.evaluate(() => document.fonts.ready.then(() => document.fonts.check('32px "Pirata One"')))).toBe(true);
    expect(external).toEqual([]);
    await info.attach('celular', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });
  });
});

test.describe('Página pública: casos de borda', () => {
  test('medidas fora do limite mostram o erro, e mudar um campo apaga o preço antigo', async ({ page }, info) => {
    await page.goto('/');
    await quote(page, '500', '10');
    await expect(page.getByRole('alert')).toContainText('Informe a largura');
    await info.attach('largura inválida', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });

    await quote(page, '10', '10');
    await expect(price(page)).toBeVisible();
    await page.getByLabel('Largura (cm)').fill('11');
    await expect(price(page)).toHaveCount(0);
  });
});

test.describe('Página pública: falhas', () => {
  test('com o Booking fora do ar, o orçamento avisa e mantém as medidas', async ({ page, stack }) => {
    await page.goto('/');
    await expect(page.getByLabel('Largura (cm)')).toBeVisible();
    await stack.stop('Booking');
    try {
      await quote(page, '12', '8');
      await expect(page.getByRole('alert')).toContainText('Não foi possível calcular');
      await expect(page.getByLabel('Largura (cm)')).toHaveValue('12');
    } finally {
      await stack.start('Booking');
    }
  });
});
