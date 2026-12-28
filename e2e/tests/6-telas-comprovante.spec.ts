import type { APIRequestContext } from '@playwright/test';
import { payload, waitForEmail, mailpit } from '../support/api.ts';
import { expect, test } from '../support/stack.ts';

// A página aberta pelo link do e-mail.
test.use({ baseURL: 'http://localhost:4200', timezoneId: 'America/Sao_Paulo', locale: 'pt-BR' });

const pdf = { name: 'comprovante.pdf', mimeType: 'application/pdf', buffer: Buffer.from('%PDF-1.7 comprovante') };

/** Reserva e tira do e-mail o caminho do link, como o cliente faria. */
async function linkFor(request: APIRequestContext) {
  const data = payload();
  expect((await request.post('/v1/public/ana/bookings', { data })).status()).toBe(201);
  const email = await waitForEmail(request, data.clientEmail);
  const text = (await (await request.get(`${mailpit}/api/v1/message/${email.ID}`)).json()).Text as string;
  return text.match(/\/comprovante#[\w.-]+/)![0];
}

test.beforeEach(async ({ stack }) => {
  await stack.start('Web');
  await stack.restart('Gateway'); // zera o limite de requisições
});

test.describe('Tela do comprovante: caminho feliz', () => {
  test('o cliente abre o link, escolhe o arquivo e vê que está em análise', async ({ page, request }, info) => {
    await page.goto(await linkFor(request));
    await expect(page.getByText('Aguardando comprovante')).toBeVisible();
    await expect(page.getByRole('button', { name: 'Enviar comprovante' })).toBeDisabled();
    await info.attach('antes de enviar', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });

    await page.getByLabel('Comprovante').setInputFiles(pdf);
    await page.getByRole('button', { name: 'Enviar comprovante' }).click();

    await expect(page.getByRole('status')).toContainText('Comprovante recebido');
    await expect(page.getByLabel('Comprovante')).toHaveCount(0);
    await info.attach('em análise', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });
    await page.reload();
    await expect(page.getByText('Comprovante em análise')).toBeVisible();
  });
});

test.describe('Tela do comprovante: segurança', () => {
  test('link adulterado ou sem token não mostra a reserva, e o token não vai na URL das chamadas', async ({ page, request }) => {
    const link = await linkFor(request);
    const urls: string[] = [];
    page.on('request', (r) => urls.push(r.url()));

    await page.goto(`${link}x`);
    await expect(page.getByRole('alert')).toContainText('não vale mais');
    await expect(page.getByLabel('Comprovante')).toHaveCount(0);
    await page.goto('/comprovante');
    await expect(page.getByRole('alert')).toContainText('não vale mais');

    const token = link.split('#')[1];
    expect(urls.filter((url) => url.includes('/v1/') && url.includes(token))).toEqual([]);
  });
});

test.describe('Tela do comprovante: casos de borda', () => {
  test('arquivo grande demais ou de outro tipo é recusado com aviso', async ({ page, request }, info) => {
    await page.goto(await linkFor(request));
    const input = page.getByLabel('Comprovante');

    await input.setInputFiles({ ...pdf, buffer: Buffer.alloc(5 * 1024 * 1024 + 1) });
    await expect(page.getByRole('alert')).toContainText('até 5 MB');
    await expect(page.getByRole('button', { name: 'Enviar comprovante' })).toBeDisabled();

    await input.setInputFiles({ name: 'falso.pdf', mimeType: 'application/pdf', buffer: Buffer.from('não sou um PDF') });
    await page.getByRole('button', { name: 'Enviar comprovante' }).click();
    await expect(page.getByRole('alert')).toContainText('Envie uma imagem');
    await info.attach('tipo recusado', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });
  });
});

test.describe('Tela do comprovante: falhas', () => {
  test('com o armazenamento parado, avisa e dá para tentar de novo', async ({ page, request, stack }) => {
    await page.goto(await linkFor(request));
    await page.getByLabel('Comprovante').setInputFiles(pdf);
    stack.compose('stop', 'storage');
    try {
      await page.getByRole('button', { name: 'Enviar comprovante' }).click();
      await expect(page.getByRole('alert')).toContainText('Não foi possível enviar', { timeout: 90_000 });
      await expect(page.getByRole('button', { name: 'Enviar comprovante' })).toBeEnabled();
    } finally {
      stack.compose('start', 'storage');
    }
    await expect(async () => {
      // Um envio lento pode dar certo depois: aí o botão já sumiu e não há o que clicar.
      const button = page.getByRole('button', { name: 'Enviar comprovante' });
      if (await button.isVisible()) await button.click({ timeout: 5_000 });
      await expect(page.getByRole('status')).toContainText('Comprovante recebido', { timeout: 5_000 });
    }).toPass({ timeout: 90_000 });
  });
});
