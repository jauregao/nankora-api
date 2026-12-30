import type { Page } from '@playwright/test';
import { book, createOrder, csrf, freeSlots, newClient, review } from '../support/agenda.ts';
import { emailsTo } from '../support/api.ts';
import { env, expect, test } from '../support/stack.ts';

// Painel do tatuador (ADR 0027): agenda, remarcar, cancelar, bloquear e nome social.
const browserOptions = { baseURL: 'http://nankora.localhost:4200', locale: 'pt-BR', timezoneId: 'America/Sao_Paulo' };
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
  await page.waitForURL('http://nankora.localhost:4200/painel');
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
  test('nome social, remarcação aceita pelo cliente e cancelamento', async ({ browser }, info) => {
    test.setTimeout(240_000);
    const client = await newClient(browser);
    const studio = await (await browser.newContext(browserOptions)).newPage();
    await signIn(studio);
    const name = `Rita ${Date.now()}`;
    const order = await (await createOrder(client, {}, { clientName: 'Rui Civil', socialName: name })).json();
    const orderId: string = order.id;
    const approved = await studio.request.post(`/v1/studio/orders/${orderId}/approve`, {
      headers: csrf,
      data: { price: order.minPrice, minutes: 60 },
    });
    expect(approved.status()).toBe(200);
    const [startsAt] = await freeSlots(client, orderId);
    const booking = await (await book(client, orderId, startsAt)).json();
    // O nome civil só aparece ao estúdio enquanto há comprovante para conferir.
    await studio.goto(`/painel/orcamentos/${orderId}`);
    await expect(studio.getByText('Nome no comprovante: Rui Civil')).toBeVisible();
    await info.attach('conferência com nome social', { body: await studio.screenshot({ fullPage: true }), contentType: 'image/png' });
    expect((await review(studio, booking.booking.id, 'approve')).status()).toBe(200);
    await studio.reload();
    await expect(studio.getByText(name).first()).toBeVisible();
    await expect(studio.getByText('Rui Civil')).toHaveCount(0);
    const page = client.page;
    const subjects = () => emailsTo(page.request, client.email).then((all) => all.map((m) => m.Subject));

    await openDay(studio, startsAt, name);
    await studio.getByRole('button', { name: 'Remarcar' }).click();
    await studio.getByLabel('Novo dia').fill(await freeDay(studio, startsAt));
    await studio.getByRole('group', { name: 'Horários livres' }).getByRole('button').first().click();
    await studio.getByRole('button', { name: 'Propor horário' }).click();
    await expect(studio.getByText(/Novo horário proposto/)).toBeVisible();
    await info.attach('proposta no painel', { body: await studio.screenshot({ fullPage: true }), contentType: 'image/png' });

    await page.goto(`http://nankora.localhost:4200/meus-pedidos/${orderId}`);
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

  test('o cliente remarca, vê os cuidados, cancela e recusa o orçamento', async ({ browser }, info) => {
    test.setTimeout(240_000);
    const client = await newClient(browser);
    const studio = await (await browser.newContext(browserOptions)).newPage();
    await signIn(studio);
    const order = await (await createOrder(client, {}, { clientName: `Nina ${Date.now()}` })).json();
    await studio.request.post(`/v1/studio/orders/${order.id}/approve`, {
      headers: csrf,
      data: { price: order.minPrice, minutes: 60 },
    });
    // Longe o bastante para o cliente poder remarcar sozinho.
    const slots = await freeSlots(client, order.id);
    const startsAt = slots[slots.length - 20];
    const booking = await (await book(client, order.id, startsAt)).json();
    expect((await review(studio, booking.booking.id, 'approve')).status()).toBe(200);
    const page = client.page;
    const current = async () => (await (await page.request.get(`/v1/orders/${order.id}`)).json()) as {
      status: string;
      booking: { startsAt: string } | null;
    };

    await page.goto(`http://nankora.localhost:4200/meus-pedidos/${order.id}`);
    await page.getByRole('link', { name: 'Ver cuidados' }).click();
    await expect(page.getByRole('heading', { name: 'Cuidados' })).toBeVisible();
    await info.attach('cuidados', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });
    await page.getByRole('link', { name: 'Voltar' }).click();

    await page.getByRole('button', { name: 'Remarcar' }).click();
    const sheet = page.getByRole('dialog');
    await sheet.getByRole('group', { name: 'Horário' }).getByRole('button').first().click();
    await info.attach('remarcar', { body: await page.screenshot(), contentType: 'image/png' });
    await sheet.getByRole('button', { name: 'Remarcar' }).click();
    await expect(sheet).toHaveCount(0);
    expect((await current()).booking!.startsAt).not.toBe(booking.booking.startsAt);

    await page.getByRole('button', { name: 'Cancelar sessão' }).click();
    await info.attach('cancelar', { body: await page.screenshot(), contentType: 'image/png' });
    await sheet.getByRole('button', { name: 'Cancelar sessão' }).click();
    await expect(page.getByText('Você cancelou o horário.')).toBeVisible();

    await page.getByRole('button', { name: 'Recusar o orçamento' }).click();
    await sheet.getByRole('button', { name: 'Outros' }).click();
    await sheet.getByLabel('Escreva o motivo').fill('Vou juntar o dinheiro antes.');
    await info.attach('motivo da recusa', { body: await page.screenshot(), contentType: 'image/png' });
    await sheet.getByRole('button', { name: 'Recusar' }).click();
    await expect(page.getByRole('heading', { name: 'Você recusou o orçamento' })).toBeVisible();
    await info.attach('orçamento recusado', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });
    expect((await current()).status).toBe('Desistido');

    await studio.goto(`/painel/orcamentos/${order.id}`);
    await expect(studio.getByText('O cliente recusou o orçamento.')).toBeVisible();
    await expect(studio.getByText('Vou juntar o dinheiro antes.')).toBeVisible();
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
  test('sem sessão, o painel responde 401', async ({ request }) => {
    const id = '00000000-0000-0000-0000-000000000001';
    for (const path of ['/v1/studio/home', '/v1/studio/calendar?month=2027-01', `/v1/studio/orders/${id}`])
      expect((await request.get(path)).status()).toBe(401);
  });
});

test.describe('Painel: vitrine', () => {
  test('o flash e a foto que o estúdio envia aparecem na página pública', async ({ browser }, info) => {
    test.setTimeout(120_000);
    const studio = await (await browser.newContext(browserOptions)).newPage();
    await signIn(studio);
    const { slug } = await (await studio.request.get('/v1/studio/me')).json();

    // Uma imagem de verdade, desenhada na hora.
    const canvas = await studio.context().newPage();
    await canvas.setViewportSize({ width: 400, height: 400 });
    await canvas.setContent('<body style="margin:0;background:#e9e1d4;font:220px serif;display:grid;place-items:center;height:400px">✦');
    const photo = { name: 'adaga.png', mimeType: 'image/png', buffer: await canvas.screenshot() };
    await canvas.close();

    const name = `Adaga ${Date.now()}`;
    await studio.goto('/painel/flashes');
    await studio.getByRole('button', { name: 'Adicionar flash' }).click();
    await studio.getByLabel('Imagem do flash').setInputFiles(photo);
    await studio.getByLabel('Nome').fill(name);
    await studio.getByLabel('Preço (R$)').fill('250');
    await studio.getByLabel('Tamanho (cm)').fill('8');
    await studio.getByRole('button', { name: 'Salvar flash' }).click();
    const flash = studio.getByRole('button', { name: new RegExp(name) });
    await expect(flash).toContainText('Disponível');
    await info.attach('flashes', { body: await studio.screenshot({ fullPage: true }), contentType: 'image/png' });

    await flash.click();
    await studio.getByRole('button', { name: 'Vendido' }).click();
    await info.attach('editar flash', { body: await studio.screenshot({ fullPage: true }), contentType: 'image/png' });
    await studio.getByRole('button', { name: 'Salvar flash' }).click();
    await expect(flash).toContainText('Vendido');

    const shown = await (await studio.request.get(`/v1/public/${slug}/showcase`)).json();
    const item = shown.flashes.find((f: { name: string }) => f.name === name);
    expect((await studio.request.get(`/v1/public/${slug}/showcase/${item.id}/photo`)).status()).toBe(200);

    await studio.getByRole('button', { name: 'Galeria' }).click();
    const gallery = studio.getByRole('img', { name: /Foto \d+ da galeria/ });
    await expect(studio.getByText(/de 30 fotos/)).toBeVisible();
    const before = await gallery.count();
    await studio.getByLabel('A pessoa tatuada autorizou o uso destas fotos.').check();
    await studio.locator('input[type=file]').setInputFiles(photo);
    await expect(gallery).toHaveCount(before + 1);
    await info.attach('galeria', { body: await studio.screenshot({ fullPage: true }), contentType: 'image/png' });
    await studio.setViewportSize({ width: 390, height: 844 });
    await info.attach('galeria no celular', { body: await studio.screenshot({ fullPage: true }), contentType: 'image/png' });

    // Limpa o que criou: a galeria tem limite.
    await studio.getByRole('button', { name: 'Remover a foto 1', exact: true }).click();
    await studio.getByRole('button', { name: 'Remover', exact: true }).last().click();
    await expect(gallery).toHaveCount(before);
    await studio.getByRole('button', { name: 'Flashes' }).first().click();
    await flash.click();
    await studio.getByRole('button', { name: 'Remover flash' }).click();
    await studio.getByRole('dialog').getByRole('button', { name: 'Remover' }).click();
    await expect(flash).toHaveCount(0);
  });
});

test.describe('Painel: minha página', () => {
  test('arrastar uma seção ou usar as setas muda a ordem, e ela fica salva', async ({ page: studio }) => {
    await studio.goto('/painel/pagina');
    await studio.getByRole('link', { name: 'Entrar' }).click();
    await studio.locator('#username').fill('ana');
    await studio.locator('#password').fill(env.DEV_USER_PASSWORD);
    await studio.locator('#kc-login').click();
    const rows = studio.locator('.controles ol li');
    await expect(rows.first()).toBeVisible();
    const order = async () => (await rows.locator('label').allInnerTexts()).map((text) => text.trim());
    const saved = () => studio.waitForResponse((r) => r.request().method() === 'PUT' && r.url().includes('/page'));
    const before = await order();

    const handle = (await rows.nth(0).getByRole('button').boundingBox())!;
    const target = (await rows.nth(2).boundingBox())!;
    let response = saved();
    await studio.mouse.move(handle.x + handle.width / 2, handle.y + handle.height / 2);
    await studio.mouse.down();
    await studio.mouse.move(handle.x + handle.width / 2, target.y + target.height * 0.8, { steps: 12 });
    await studio.mouse.up();
    await response;
    await studio.reload();
    await expect(rows.first()).toBeVisible();
    expect(await order()).toEqual([before[1], before[2], before[0], ...before.slice(3)]);

    const moved = studio.getByRole('button', { name: `Mover ${before[0]}:` });
    for (let i = 0; i < 2; i++) {
      response = saved();
      await moved.press('ArrowUp');
      await response;
    }
    expect(await order()).toEqual(before);
  });

  test('o rascunho só aparece na página pública depois de publicado', async ({ browser }, info) => {
    test.setTimeout(120_000);
    const studio = await (await browser.newContext(browserOptions)).newPage();
    await signIn(studio);
    const visitor = await (await browser.newContext(browserOptions)).newPage();
    const open = async () => {
      await visitor.goto('http://ana.nankora.localhost:4200/');
      await expect(visitor.getByRole('heading', { level: 1 })).toBeVisible();
    };
    const contact = visitor.getByRole('heading', { name: 'Contato' });

    await studio.goto('/painel/pagina');
    const toggle = studio.getByRole('switch', { name: 'Contato' });
    // Parte sempre da página com o contato ligado e publicado.
    if (!(await toggle.isChecked())) await toggle.check();
    await publish();
    await open();
    await expect(contact).toBeVisible();

    await toggle.uncheck();
    await expect(studio.getByText('Rascunho salvo, ainda não publicado')).toBeVisible();
    await open();
    await expect(contact).toBeVisible();
    await info.attach('editor da página', { body: await studio.screenshot({ fullPage: true }), contentType: 'image/png' });

    await publish();
    await open();
    await expect(contact).toHaveCount(0);
    await info.attach('página do tatuador', { body: await visitor.screenshot({ fullPage: true }), contentType: 'image/png' });
    await visitor.setViewportSize({ width: 390, height: 844 });
    await info.attach('página do tatuador no celular', { body: await visitor.screenshot({ fullPage: true }), contentType: 'image/png' });

    await toggle.check();
    await publish();

    async function publish() {
      await expect(studio.getByText(/Tudo publicado|ainda não publicado/)).toBeVisible();
      const button = studio.getByRole('button', { name: 'Publicar' }).first();
      if (await button.isDisabled()) return;
      await button.click();
      await studio.getByRole('dialog').getByRole('button', { name: 'Publicar' }).click();
      await expect(studio.getByText(/Tudo publicado/)).toBeVisible();
    }
  });
});
