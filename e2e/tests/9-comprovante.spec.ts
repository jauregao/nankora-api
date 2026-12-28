import type { APIRequestContext } from '@playwright/test';
import { emailsTo, login, mailpit, payload, post, waitForEmail } from '../support/api.ts';
import { expect, test } from '../support/stack.ts';

const pdf = Buffer.from('%PDF-1.7 comprovante de teste');

/** O texto do e-mail, para achar o link como o cliente acharia. */
async function textOf(request: APIRequestContext, id: string): Promise<string> {
  return (await (await request.get(`${mailpit}/api/v1/message/${id}`)).json()).Text;
}

async function book(request: APIRequestContext) {
  const data = payload();
  const created = await request.post('/v1/public/ana/bookings', { data });
  expect(created.status()).toBe(201);
  const email = await waitForEmail(request, data.clientEmail);
  const token = (await textOf(request, email.ID)).match(/comprovante#([\w.-]+)/)![1];
  return { id: (await created.json()).id as string, token, data };
}

const send = (request: APIRequestContext, token: string, buffer = pdf) =>
  request.post('/v1/public/proof', {
    headers: { 'X-Booking-Token': token },
    multipart: { file: { name: 'comprovante.pdf', mimeType: 'application/pdf', buffer } },
  });

test.beforeEach(async ({ stack }) => stack.restart('Gateway')); // zera o limite de requisições

test.describe('Comprovante: caminho feliz', () => {
  test('o cliente envia pelo link do e-mail, o tatuador é avisado e baixa o arquivo', async ({ page, request }, info) => {
    const { id, token } = await book(request);
    const before = (await emailsTo(request, 'ana@nankora.test')).length;

    const sent = await send(request, token);

    expect(sent.status()).toBe(200);
    expect(await sent.json()).toEqual({ status: 'EmAnalise' });
    await expect.poll(async () => (await emailsTo(request, 'ana@nankora.test')).length, { timeout: 90_000 }).toBeGreaterThan(before);
    const [notice] = await emailsTo(request, 'ana@nankora.test');
    expect(notice.Subject).toBe('Comprovante para validar');
    await page.goto(`${mailpit}/view/${notice.ID}`);
    await info.attach('e-mail ao tatuador', { body: await page.screenshot(), contentType: 'image/png' });

    await login(page, 'ana');
    const file = await page.request.get(`/v1/bookings/${id}/proof`);
    expect(file.headers()['content-disposition']).toContain('attachment');
    expect(await file.body()).toEqual(pdf);
  });
});

test.describe('Comprovante: segurança', () => {
  test('token adulterado não envia, e o arquivo não abre sem login nem para outro tatuador', async ({ page, request }) => {
    const { id, token } = await book(request);

    expect((await send(request, `${token}x`)).status()).toBe(404);
    expect((await send(request, token)).status()).toBe(200);
    expect((await request.get(`/v1/bookings/${id}/proof`)).status()).toBe(401);
    await login(page, 'bruno');
    expect((await page.request.get(`/v1/bookings/${id}/proof`)).status()).toBe(404);
  });
});

test.describe('Comprovante: casos de borda', () => {
  test('um HTML com nome de PDF é recusado, e um arquivo grande demais também', async ({ request }) => {
    const { token } = await book(request);

    expect((await send(request, token, Buffer.from('<html><script>alert(1)</script>'))).status()).toBe(400);
    const big = Buffer.alloc(5 * 1024 * 1024 + 1);
    pdf.copy(big);
    expect((await send(request, token, big)).status()).toBe(400);
  });

  test.fixme('tela de envio no front: o link do e-mail ainda não tem página (só a API)', async () => {});
  test.fixme('prazo de retenção do arquivo ainda não definido (ADR 0007)', async () => {});
});

test.describe('Comprovante: falhas', () => {
  test('com o armazenamento parado o envio falha e a reserva continua esperando o comprovante', async ({ request, stack }, info) => {
    const { token } = await book(request);
    stack.compose('stop', 'storage');
    try {
      expect((await send(request, token)).status()).toBe(500);
      const status = await request.get('/v1/public/proof', { headers: { 'X-Booking-Token': token } });
      expect((await status.json()).status).toBe('AguardandoComprovante');
    } finally {
      stack.compose('start', 'storage');
    }

    await expect.poll(() => send(request, token).then((r) => r.status()), { timeout: 60_000, intervals: [3_000] }).toBe(200);
    await info.attach('enviado depois que o armazenamento voltou', { body: 'ok', contentType: 'text/plain' });
  });
});

test.describe('Validação: caminho feliz', () => {
  test('o tatuador recusa, o cliente reenvia, o tatuador aprova e o cliente é avisado', async ({ page, request }, info) => {
    const { id, token, data } = await book(request);
    const subjects = () => emailsTo(request, data.clientEmail).then((all) => all.map((m) => m.Subject));
    await login(page, 'ana');
    const review = (action: string, body?: object) =>
      page.request.post(`/v1/bookings/${id}/${action}`, { headers: { 'X-CSRF': '1' }, data: body });

    await send(request, token);
    expect((await review('reject', { reasonCode: 'unreadable' })).status()).toBe(200);
    await expect.poll(subjects, { timeout: 90_000 }).toContain('Seu comprovante foi recusado');
    expect((await send(request, token)).status()).toBe(200);
    expect((await review('approve')).status()).toBe(200);
    await expect.poll(subjects, { timeout: 90_000 }).toContain('Sua reserva está confirmada');

    const [last] = await emailsTo(request, data.clientEmail);
    await page.goto(`${mailpit}/view/${last.ID}`);
    await info.attach('confirmação ao cliente', { body: await page.screenshot(), contentType: 'image/png' });
  });
});

test.describe('Validação: lembrete', () => {
  // Intervalo de segundos em vez de 4 horas, só enquanto este teste roda.
  test.beforeAll(async ({ stack }) => {
    process.env.Bookings__ReminderInterval = '00:00:05';
    process.env.Bookings__ExpirationInterval = '00:00:01';
    await stack.restart('Booking');
  });
  test.afterAll(async ({ stack }) => {
    delete process.env.Bookings__ReminderInterval;
    delete process.env.Bookings__ExpirationInterval;
    await stack.restart('Booking');
  });

  test('sem resposta, o tatuador recebe um lembrete por e-mail', async ({ request }) => {
    const { token } = await book(request);
    expect((await send(request, token)).status()).toBe(200);

    await expect
      .poll(async () => (await emailsTo(request, 'ana@nankora.test')).map((m) => m.Subject), { timeout: 90_000 })
      .toContain('Lembrete: comprovante esperando sua resposta');
  });
});

test.describe('Validação: segurança', () => {
  test('sem sessão, sem X-CSRF ou sendo outro tatuador, ninguém aprova', async ({ page, request }) => {
    const { id, token } = await book(request);
    await send(request, token);
    const url = `/v1/bookings/${id}/approve`;

    expect((await request.post(url)).status()).toBe(401);
    await login(page, 'bruno');
    expect((await page.request.post(url, { headers: { 'X-CSRF': '1' } })).status()).toBe(404);
    await page.context().clearCookies();
    await login(page, 'ana');
    expect((await page.request.post(url)).status()).toBe(403);
    const status = await request.get('/v1/public/proof', { headers: { 'X-Booking-Token': token } });
    expect((await status.json()).status).toBe('EmAnalise');
  });

  test.fixme('botões de aprovar e recusar no painel (só a API)', async () => {});
});
