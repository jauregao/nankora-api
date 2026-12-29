import type { Browser, Page } from '@playwright/test';
import { approvedOrder, newClient, pdf } from '../support/agenda.ts';
import { emailsTo } from '../support/api.ts';
import { env, expect, test } from '../support/stack.ts';

// Pelas telas: do pedido aprovado ao horário confirmado. O pedido em si é testado em 14-pedidos.
test.use({ baseURL: 'http://localhost:4200', timezoneId: 'America/Sao_Paulo', locale: 'pt-BR' });

const proof = { name: 'comprovante.pdf', mimeType: 'application/pdf', buffer: pdf };

test.beforeEach(async ({ stack }) => {
  await stack.start('Web');
  await stack.restart('Gateway'); // zera o limite de requisições
});

async function signIn(page: Page, user: string, password: string) {
  await page.locator('#username').fill(user);
  await page.locator('#password').fill(password);
  await page.locator('#kc-login').click();
}

/** Um pedido aprovado, com o cliente e o tatuador já nas telas. */
async function scenario(browser: Browser) {
  // A conta e o pedido nascem pela API; a mesma sessão vale nas telas, porque o cookie é do localhost.
  const client = await newClient(browser);
  const studio = await (await browser.newContext({ baseURL: 'http://localhost:4200', locale: 'pt-BR', timezoneId: 'America/Sao_Paulo' })).newPage();
  await studio.goto('/painel');
  await studio.getByRole('link', { name: 'Entrar' }).click();
  await signIn(studio, 'ana', env.DEV_USER_PASSWORD);
  await studio.waitForURL('http://localhost:4200/painel');
  const orderId = await approvedOrder(client, studio);
  return { client, studio, orderId };
}

async function bookOnScreen(page: Page, orderId: string) {
  await page.goto(`http://localhost:4200/meus-pedidos/${orderId}`);
  await page.getByRole('link', { name: 'Marcar horário' }).click();
  await page.locator('app-month-calendar .livre').first().click();
  await page.locator('app-month-calendar .horarios button').first().click();
  await expect(page.getByRole('heading', { name: 'Pague o sinal' })).toBeVisible();
  await page.getByLabel('Nenhuma das opções').check();
  await page.getByLabel(/Aceito o termo/).check();
  await page.getByLabel(/Comprovante/).setInputFiles(proof);
  await page.getByRole('button', { name: 'Marcar e enviar comprovante' }).click();
}

test.describe('Agenda nas telas: caminho feliz', () => {
  test('marca, tem o comprovante recusado, reenvia e recebe a confirmação', async ({ browser }, info) => {
    const { client, studio, orderId } = await scenario(browser);
    const page = client.page;
    const subjects = () => emailsTo(page.request, client.email).then((all) => all.map((m) => m.Subject));

    await bookOnScreen(page, orderId);
    await expect(page.getByRole('heading', { name: /conferir$/ })).toBeVisible();
    await info.attach('esperando o estúdio', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });

    await studio.goto(`/painel/orcamentos/${orderId}`);
    const download = studio.waitForEvent('download');
    await studio.getByRole('link', { name: 'Baixar', exact: true }).click();
    expect((await download).suggestedFilename()).toBe('comprovante.pdf');
    await studio.getByRole('button', { name: 'Recusar comprovante' }).click();
    await studio.getByLabel('O que está errado').fill('A imagem está cortada.');
    await studio.getByRole('button', { name: 'Recusar e avisar' }).click();
    await expect(studio.getByRole('heading', { name: 'Esperando novo comprovante' })).toBeVisible();
    await expect.poll(subjects, { timeout: 90_000 }).toContain('Seu comprovante foi recusado');

    await page.reload();
    await expect(page.getByText('A imagem está cortada.')).toBeVisible();
    await page.getByLabel(/Novo comprovante/).setInputFiles(proof);
    await page.getByRole('button', { name: 'Enviar de novo' }).click();
    await expect(page.getByRole('heading', { name: /conferir$/ })).toBeVisible();

    await studio.reload();
    await studio.getByRole('button', { name: 'Confirmar sessão' }).click();
    await expect(studio.getByRole('heading', { name: 'Horário confirmado' })).toBeVisible();
    await info.attach('confirmada no painel', { body: await studio.screenshot({ fullPage: true }), contentType: 'image/png' });
    await expect.poll(subjects, { timeout: 90_000 }).toContain('Sua reserva está confirmada');

    await page.reload();
    await expect(page.getByRole('heading', { name: 'Sessão confirmada' })).toBeVisible();
    await info.attach('confirmada para o cliente', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });
  });
});

test.describe('Agenda nas telas: casos de borda', () => {
  test('decisão tomada em outra aba avisa que o pedido mudou', async ({ browser }) => {
    const { client, studio, orderId } = await scenario(browser);
    await bookOnScreen(client.page, orderId);
    await expect(client.page.getByRole('heading', { name: /conferir$/ })).toBeVisible();

    await studio.goto(`/painel/orcamentos/${orderId}`);
    const other = await studio.context().newPage();
    await other.goto(`/painel/orcamentos/${orderId}`);
    await other.getByRole('button', { name: 'Confirmar sessão' }).click();
    await expect(other.getByRole('heading', { name: 'Horário confirmado' })).toBeVisible();
    await studio.getByRole('button', { name: 'Confirmar sessão' }).click();

    await expect(studio.getByRole('heading', { name: 'Este pedido já mudou' })).toBeVisible();
  });
});
