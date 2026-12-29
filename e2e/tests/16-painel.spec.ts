import type { Page } from '@playwright/test';
import { book, createOrder, csrf, freeSlots, newClient, review } from '../support/agenda.ts';
import { emailsTo } from '../support/api.ts';
import { env, expect, test } from '../support/stack.ts';

// Painel do tatuador (ADR 0027): agenda, remarcar, cancelar, bloquear e ficha de saúde.
const browserOptions = { baseURL: 'http://localhost:4200', locale: 'pt-BR', timezoneId: 'America/Sao_Paulo' };
test.use(browserOptions);

test.beforeEach(async ({ stack }) => {
  await stack.start('Web');
  await stack.restart('Gateway'); // zera o limite de requisições
});

async function signIn(page: Page) {
  await page.goto('/painel');
  await page.getByRole('link', { name: 'Entrar' }).click();
  await page.locator('#username').fill('ana');
  await page.locator('#password').fill(env.DEV_USER_PASSWORD);
  await page.locator('#kc-login').click();
  await page.waitForURL('http://localhost:4200/painel');
}

/** Abre a agenda no dia da sessão e deixa a sessão deste cliente aberta. */
async function openDay(studio: Page, startsAt: string, name: string) {
  await studio.goto('/painel/calendario');
  const day = studio.locator(`[data-date="${startsAt.slice(0, 10)}"]`);
  const first = studio.locator('[data-date]').first();
  await expect(first).toBeVisible();
  for (let step = 0; step < 4 && (await day.count()) === 0; step++) {
    const shown = (await first.getAttribute('data-date'))!;
    await studio.getByRole('button', { name: 'Próximo mês' }).click();
    // Só segue quando o mês novo estiver na tela, para não passar direto.
    await expect(first).not.toHaveAttribute('data-date', shown);
  }
  await day.click();
  const open = studio.locator('article.aberta').filter({ hasText: name });
  const closed = studio.locator('button.fechada').filter({ hasText: name });
  await expect(open.or(closed)).toBeVisible();
  if (await closed.count()) await closed.click();
  await expect(open).toBeVisible();
}

/** O primeiro dia, depois da sessão, em que o estúdio tem horário livre. */
async function freeDay(studio: Page, after: string): Promise<string> {
  const date = new Date(`${after.slice(0, 10)}T12:00:00Z`);
  for (let day = 0; day < 30; day++) {
    date.setUTCDate(date.getUTCDate() + 1);
    const value = date.toISOString().slice(0, 10);
    const response = await studio.request.get(`/v1/studio/slots?date=${value}&minutes=60`);
    if (((await response.json()) as string[]).length) return value;
  }
  throw new Error('nenhum dia livre em 30 dias');
}

test.describe('Painel: caminho feliz', () => {
  test('ficha de saúde, remarcação aceita pelo cliente e cancelamento', async ({ browser }, info) => {
    test.setTimeout(240_000);
    const client = await newClient(browser);
    const studio = await (await browser.newContext(browserOptions)).newPage();
    await signIn(studio);
    const name = `Rita ${Date.now()}`;
    const order = await (await createOrder(client, {}, { clientName: name })).json();
    const orderId: string = order.id;
    const approved = await studio.request.post(`/v1/studio/orders/${orderId}/approve`, {
      headers: csrf,
      data: { price: order.minPrice, minutes: 60 },
    });
    expect(approved.status()).toBe(200);
    const [startsAt] = await freeSlots(client, orderId);
    const booking = await (await book(client, orderId, startsAt)).json();
    expect((await review(studio, booking.booking.id, 'approve')).status()).toBe(200);
    const page = client.page;
    const subjects = () => emailsTo(page.request, client.email).then((all) => all.map((m) => m.Subject));

    await page.goto(`http://localhost:4200/meus-pedidos/${orderId}/saude`);
    await page.getByLabel('Queloide').check();
    await page.getByLabel(/As respostas são verdadeiras/).check();
    await page.getByRole('button', { name: 'Enviar ficha' }).click();
    await expect(page.getByRole('status')).toContainText('Ficha enviada');

    await studio.goto(`/painel/orcamentos/${orderId}`);
    await studio.getByRole('link', { name: 'Ver ficha de saúde' }).click();
    await expect(studio.getByText('Atenção: tendência a queloide')).toBeVisible();
    await info.attach('ficha no painel', { body: await studio.screenshot({ fullPage: true }), contentType: 'image/png' });

    await openDay(studio, startsAt, name);
    await studio.getByRole('button', { name: 'Remarcar' }).click();
    await studio.getByLabel('Novo dia').fill(await freeDay(studio, startsAt));
    await studio.getByRole('group', { name: 'Horários livres' }).getByRole('button').first().click();
    await studio.getByRole('button', { name: 'Propor horário' }).click();
    await expect(studio.getByText(/Novo horário proposto/)).toBeVisible();
    await info.attach('proposta no painel', { body: await studio.screenshot({ fullPage: true }), contentType: 'image/png' });

    await page.goto(`http://localhost:4200/meus-pedidos/${orderId}`);
    await page.getByRole('button', { name: 'Aceitar novo horário' }).click();
    await expect(page.getByRole('button', { name: 'Aceitar novo horário' })).toHaveCount(0);
    const moved = (await (await page.request.get(`/v1/orders/${orderId}`)).json()).booking.startsAt;
    expect(moved.slice(0, 10)).not.toBe(startsAt.slice(0, 10));

    await openDay(studio, moved, name);
    await studio.getByRole('button', { name: 'Cancelar', exact: true }).click();
    await studio.getByLabel('Motivo').fill('Imprevisto no estúdio.');
    await studio.getByRole('button', { name: 'Cancelar sessão' }).click();
    await expect(studio.getByRole('dialog')).toHaveCount(0);
    await expect.poll(subjects, { timeout: 90_000 }).toContain('Sessão cancelada');

    await page.reload();
    await expect(page.getByText('Imprevisto no estúdio.')).toBeVisible();
    await expect(page.getByRole('link', { name: 'Marcar horário' })).toBeVisible();
    await info.attach('cancelada para o cliente', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });
    await studio.context().close();
  });

  test('o faturamento mostra a sessão confirmada por situação e por cliente', async ({ browser }, info) => {
    test.setTimeout(180_000);
    const client = await newClient(browser);
    const studio = await (await browser.newContext(browserOptions)).newPage();
    await signIn(studio);
    const name = `Vera ${Date.now()}`;
    const order = await (await createOrder(client, {}, { clientName: name })).json();
    await studio.request.post(`/v1/studio/orders/${order.id}/approve`, {
      headers: csrf,
      data: { price: order.minPrice, minutes: 60 },
    });
    const [startsAt] = await freeSlots(client, order.id);
    const booking = await (await book(client, order.id, startsAt)).json();
    expect((await review(studio, booking.booking.id, 'approve')).status()).toBe(200);

    await studio.getByRole('link', { name: 'Faturamento' }).click();
    await studio.getByRole('button', { name: 'Escolher datas' }).click();
    await studio.getByLabel('De').fill(startsAt.slice(0, 10));
    await studio.getByLabel('Até').fill(startsAt.slice(0, 10));
    await studio.getByRole('button', { name: 'Ver período' }).click();
    await expect(studio.getByRole('row', { name: new RegExp(name) })).toContainText('1');
    await expect(studio.getByRole('row', { name: /^Confirmado/ })).toBeVisible();
    await info.attach('faturamento', { body: await studio.screenshot({ fullPage: true }), contentType: 'image/png' });
    await studio.setViewportSize({ width: 390, height: 844 });
    await info.attach('faturamento no celular', { body: await studio.screenshot({ fullPage: true }), contentType: 'image/png' });
    await client.page.context().close();
    await studio.context().close();
  });

  test('bloqueia um dia e desbloqueia', async ({ page }) => {
    await signIn(page);
    await page.goto('/painel/calendario');
    // Bem à frente, onde não há sessão.
    const date = new Date();
    date.setUTCDate(date.getUTCDate() + 80);
    const value = date.toISOString().slice(0, 10);

    await page.getByRole('button', { name: /^Bloquear/ }).first().click();
    await page.getByLabel('De', { exact: true }).fill(value);
    await page.getByLabel('Até', { exact: true }).fill(value);
    const note = `Convenção ${Date.now()}`;
    await page.getByLabel(/Anotação/).fill(note);
    await page.getByRole('button', { name: 'Bloquear', exact: true }).last().click();
    await expect(page.getByRole('dialog')).toHaveCount(0);

    const month = value.slice(0, 7);
    const calendar = await (await page.request.get(`/v1/studio/calendar?month=${month}`)).json();
    const block = calendar.blocks.find((b: { note: string }) => b.note === note);
    expect(block).toBeTruthy();
    expect((await page.request.delete(`/v1/studio/blocks/${block.id}`, { headers: { 'X-CSRF': '1' } })).status()).toBe(204);
  });
});

test.describe('Painel: segurança', () => {
  test('sem sessão, o painel e a ficha respondem 401', async ({ request }) => {
    const id = '00000000-0000-0000-0000-000000000001';
    for (const path of ['/v1/studio/home', '/v1/studio/calendar?month=2027-01', `/v1/studio/orders/${id}/health`, `/v1/orders/${id}/health`])
      expect((await request.get(path)).status()).toBe(401);
  });
});
