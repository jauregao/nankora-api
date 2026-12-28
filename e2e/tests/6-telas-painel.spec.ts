import type { APIRequestContext, Page } from '@playwright/test';
import { emailsTo, mailpit, payload, uniqueEmail, waitForEmail } from '../support/api.ts';
import { env, expect, test } from '../support/stack.ts';

// Painel do tatuador: validar comprovantes e configurar preços.
test.use({ baseURL: 'http://localhost:4200', timezoneId: 'America/Sao_Paulo', locale: 'pt-BR' });

async function signIn(page: Page, user: 'ana' | 'bruno', path = '/painel') {
  await page.goto(path);
  await page.getByRole('link', { name: 'Entrar' }).click();
  await page.locator('#username').fill(user);
  await page.locator('#password').fill(env.DEV_USER_PASSWORD);
  await page.locator('#kc-login').click();
  await page.waitForURL(`http://localhost:4200${path}`);
}

/** Uma reserva da ana já com comprovante enviado. */
async function pending(request: APIRequestContext) {
  const name = `Painel ${uniqueEmail().slice(8, 16)}`;
  const data = payload({ clientName: name });
  expect((await request.post('/v1/public/ana/bookings', { data })).status()).toBe(201);
  const email = await waitForEmail(request, data.clientEmail);
  const text = (await (await request.get(`${mailpit}/api/v1/message/${email.ID}`)).json()).Text as string;
  const sent = await request.post('/v1/public/proof', {
    headers: { 'X-Booking-Token': text.match(/comprovante#([\w.-]+)/)![1] },
    multipart: { file: { name: 'c.pdf', mimeType: 'application/pdf', buffer: Buffer.from('%PDF-1.7 painel') } },
  });
  expect(sent.status()).toBe(200);
  return { name, email: data.clientEmail };
}

/** Abre o painel filtrado e acha a linha; ela pode estar além da primeira página. */
async function rowOf(page: Page, name: string) {
  await page.getByLabel('Só os que esperam minha resposta').check();
  const row = page.getByRole('row').filter({ hasText: name });
  while (!(await row.isVisible())) {
    await expect(page.locator('tbody tr').first()).toBeVisible();
    await page.getByRole('button', { name: 'Próxima' }).click({ timeout: 10_000 });
  }
  return row;
}

const subjects = (request: APIRequestContext, address: string) => async () =>
  (await emailsTo(request, address)).map((m) => m.Subject);

test.beforeEach(async ({ stack }) => {
  await stack.start('Web');
  await stack.restart('Gateway'); // zera o limite de requisições
});

test.describe('Painel: caminho feliz', () => {
  test('a tatuadora baixa o comprovante, aprova e o cliente é avisado', async ({ page, request }, info) => {
    const { name, email } = await pending(request);
    await signIn(page, 'ana');
    const row = await rowOf(page, name);
    await info.attach('pendentes', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });

    const download = page.waitForEvent('download');
    await row.getByRole('link', { name: 'Baixar' }).click();
    expect((await download).suggestedFilename()).toBe('comprovante.pdf');

    await row.getByRole('button', { name: 'Aprovar' }).click();

    await expect(page.getByRole('status')).toContainText('confirmada');
    await expect(page.getByRole('cell', { name })).toHaveCount(0);
    await expect.poll(subjects(request, email), { timeout: 90_000 }).toContain('Sua reserva está confirmada');
  });

  test('recusa com motivo e o cliente recebe o novo prazo', async ({ page, request }, info) => {
    const { name, email } = await pending(request);
    await signIn(page, 'ana');
    const row = await rowOf(page, name);

    await row.getByRole('button', { name: 'Recusar' }).click();
    await row.getByLabel('Motivo da recusa').selectOption('wrong_amount');
    await info.attach('escolhendo o motivo', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });
    await row.getByRole('button', { name: 'Confirmar recusa' }).click();

    await expect(page.getByRole('status')).toContainText('recusado');
    await expect.poll(subjects(request, email), { timeout: 90_000 }).toContain('Seu comprovante foi recusado');
  });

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

    await page.goto('http://bruno.localhost:4200');
    await page.getByLabel('Largura (cm)').fill('10');
    await page.getByLabel('Altura (cm)').fill('10');
    await page.getByLabel('Parte do corpo').selectOption('braco');
    await page.getByRole('button', { name: 'Calcular orçamento' }).click();
    await expect(page.getByRole('status')).toContainText(/1\.000,00 a R\$\s?1\.000,00/);

    // A sessão é do site principal; na página do tatuador o cliente reserva sem ela.
    await page.getByLabel('Nome').fill('Cliente do Bruno');
    await page.getByLabel('E-mail').fill(uniqueEmail());
    await page.getByLabel('Início').fill(payload().startsAt.slice(0, 16));
    await page.getByRole('button', { name: 'Reservar' }).click();
    await expect(page.getByRole('status').filter({ hasText: 'Pedido registrado' })).toBeVisible();
  });
});

test.describe('Painel: segurança', () => {
  test('sem sessão, a tela de preços só oferece o login', async ({ page }) => {
    await page.goto('/painel/precos');

    await expect(page.getByRole('link', { name: 'Entrar' })).toBeVisible();
    await expect(page.getByRole('button', { name: 'Salvar preços' })).toHaveCount(0);
  });

  test('outro tatuador não vê o comprovante pendente', async ({ page, request }) => {
    const { name } = await pending(request);
    await signIn(page, 'bruno');
    await page.getByLabel('Só os que esperam minha resposta').check();

    await expect(page.locator('tbody tr').first()).toBeVisible();
    await expect(page.getByRole('cell', { name })).toHaveCount(0);
  });
});

test.describe('Painel: casos de borda', () => {
  test('decisão tomada em outra aba avisa que a reserva mudou', async ({ page, request }, info) => {
    const { name } = await pending(request);
    await signIn(page, 'ana');
    const row = await rowOf(page, name);
    const other = await page.context().newPage();
    await other.goto('http://localhost:4200/painel');
    await (await rowOf(other, name)).getByRole('button', { name: 'Aprovar' }).click();
    await expect(other.getByRole('status')).toBeVisible();

    await row.getByRole('button', { name: 'Aprovar' }).click();

    await expect(page.getByRole('alert')).toContainText('já mudou de situação');
    await info.attach('reserva já decidida', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });
  });

  test('preço inválido mostra o erro da API', async ({ page }, info) => {
    await signIn(page, 'bruno', '/painel/precos');
    await page.getByLabel('Preço por cm²').fill('-1');
    await page.getByRole('button', { name: 'Salvar preços' }).click();

    await expect(page.getByRole('alert')).toContainText('Informe um valor');
    await info.attach('preço inválido', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });
  });
});

test.describe('Painel: falhas', () => {
  test('com o Booking fora do ar, a decisão não se perde e dá para repetir', async ({ page, request, stack }) => {
    const { name } = await pending(request);
    await signIn(page, 'ana');
    const row = await rowOf(page, name);
    await stack.stop('Booking');
    try {
      await row.getByRole('button', { name: 'Aprovar' }).click();
      await expect(page.getByRole('alert')).toContainText('Não foi possível salvar');
    } finally {
      await stack.start('Booking');
    }

    await row.getByRole('button', { name: 'Aprovar' }).click();
    await expect(page.getByRole('status')).toContainText('confirmada');
  });
});
