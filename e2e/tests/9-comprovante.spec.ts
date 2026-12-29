import {
  approvedOrder,
  book,
  freeSlots,
  newClient,
  pdf,
  reserve,
  resubmit,
  review,
  statusOf,
  tattooer,
  type Person,
} from '../support/agenda.ts';
import { emailsTo, mailpit } from '../support/api.ts';
import { expect, test } from '../support/stack.ts';

const subjects = (person: Person) => () =>
  emailsTo(person.page.request, person.email).then((all) => all.map((m) => m.Subject));

test.beforeEach(async ({ stack }) => stack.restart('Gateway')); // zera o limite de requisições

test.describe('Comprovante: caminho feliz', () => {
  test('o tatuador é avisado e baixa o arquivo que o cliente mandou', async ({ browser, request }, info) => {
    const client = await newClient(browser);
    const studio = await tattooer(browser);
    const before = (await emailsTo(request, 'ana@nankora.test')).length;

    const { bookingId } = await reserve(client, studio);

    await expect.poll(async () => (await emailsTo(request, 'ana@nankora.test')).length, { timeout: 90_000 }).toBeGreaterThan(before);
    await expect
      .poll(async () => (await emailsTo(request, 'ana@nankora.test')).map((m) => m.Subject), { timeout: 90_000 })
      .toContain('Comprovante para validar');
    const notice = (await emailsTo(request, 'ana@nankora.test')).find((m) => m.Subject === 'Comprovante para validar')!;
    const view = await studio.context().newPage();
    await view.goto(`${mailpit}/view/${notice.ID}`);
    await info.attach('e-mail ao tatuador', { body: await view.screenshot(), contentType: 'image/png' });

    const file = await studio.request.get(`/v1/bookings/${bookingId}/proof`);
    expect(file.headers()['content-disposition']).toContain('attachment');
    expect(await file.body()).toEqual(pdf);
  });
});

test.describe('Comprovante: segurança', () => {
  test('só o dono do pedido e o estúdio abrem o arquivo, e ninguém aprova sem ser o tatuador', async ({ browser, request }) => {
    const client = await newClient(browser);
    const stranger = await newClient(browser);
    const ana = await tattooer(browser);
    const bruno = await tattooer(browser, 'bruno');
    const { orderId, bookingId } = await reserve(client, ana);
    const proof = `/v1/orders/${orderId}/proof`;

    expect((await client.page.request.get(proof)).status()).toBe(200);
    expect((await stranger.page.request.get(proof)).status()).toBe(404);
    expect((await stranger.page.request.get(`/v1/orders/${orderId}/availability`)).status()).toBe(404);
    expect((await request.get(proof)).status()).toBe(401);
    expect((await request.get(`/v1/bookings/${bookingId}/proof`)).status()).toBe(401);
    expect((await bruno.request.get(`/v1/bookings/${bookingId}/proof`)).status()).toBe(404);

    expect((await request.post(`/v1/bookings/${bookingId}/approve`)).status()).toBe(401);
    expect((await review(bruno, bookingId, 'approve')).status()).toBe(404);
    expect((await ana.request.post(`/v1/bookings/${bookingId}/approve`)).status()).toBe(403); // sem X-CSRF
    expect(await statusOf(client, orderId)).toBe('EmAnalise');
  });
});

test.describe('Comprovante: casos de borda', () => {
  test('um HTML com nome de PDF é recusado, e um arquivo grande demais também', async ({ browser }) => {
    const client = await newClient(browser);
    const orderId = await approvedOrder(client, await tattooer(browser));
    const [startsAt] = await freeSlots(client, orderId);

    expect((await book(client, orderId, startsAt, Buffer.from('<html><script>alert(1)</script>'))).status()).toBe(400);
    const big = Buffer.alloc(5 * 1024 * 1024 + 1);
    pdf.copy(big);
    expect([400, 413]).toContain((await book(client, orderId, startsAt, big)).status());
    expect(await statusOf(client, orderId)).toBe('Aprovado');
  });

  test.fixme('prazo de retenção do arquivo ainda não definido (ADR 0007)', async () => {});
});

test.describe('Comprovante: falhas', () => {
  test('com o armazenamento parado o envio falha, o pedido segue aprovado e dá para repetir', async ({ browser, stack }) => {
    const client = await newClient(browser);
    const orderId = await approvedOrder(client, await tattooer(browser));
    const [startsAt] = await freeSlots(client, orderId);
    stack.compose('stop', 'storage');
    try {
      expect((await book(client, orderId, startsAt)).status()).toBe(500);
      expect(await statusOf(client, orderId)).toBe('Aprovado');
    } finally {
      stack.compose('start', 'storage');
    }

    await expect
      .poll(() => book(client, orderId, startsAt).then((r) => r.status()), { timeout: 60_000, intervals: [3_000] })
      .toBe(200);
  });
});

test.describe('Validação: caminho feliz', () => {
  test('o tatuador recusa, o cliente reenvia, o tatuador confirma e o cliente é avisado', async ({ browser }, info) => {
    const client = await newClient(browser);
    const studio = await tattooer(browser);
    const { orderId, bookingId } = await reserve(client, studio);

    expect((await review(studio, bookingId, 'reject', { text: 'A imagem está ilegível.' })).status()).toBe(200);
    await expect.poll(subjects(client), { timeout: 90_000 }).toContain('Seu comprovante foi recusado');
    expect(await statusOf(client, orderId)).toBe('ComprovanteRecusado');
    expect((await resubmit(client, orderId)).status()).toBe(200);
    expect((await review(studio, bookingId, 'approve')).status()).toBe(200);
    await expect.poll(subjects(client), { timeout: 90_000 }).toContain('Sua reserva está confirmada');
    expect(await statusOf(client, orderId)).toBe('Confirmada');

    const [last] = await emailsTo(client.page.request, client.email);
    await client.page.goto(`${mailpit}/view/${last.ID}`);
    await info.attach('confirmação ao cliente', { body: await client.page.screenshot(), contentType: 'image/png' });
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

  test('sem resposta, o tatuador recebe um lembrete por e-mail', async ({ browser, request }) => {
    await reserve(await newClient(browser), await tattooer(browser));

    await expect
      .poll(async () => (await emailsTo(request, 'ana@nankora.test')).map((m) => m.Subject), { timeout: 90_000 })
      .toContain('Lembrete: comprovante esperando sua resposta');
  });
});
