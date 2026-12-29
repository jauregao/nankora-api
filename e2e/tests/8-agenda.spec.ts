import { approvedOrder, book, freeSlots, newClient, pdf, review, reserve, sql, statusOf, tattooer } from '../support/agenda.ts';
import { emailsTo } from '../support/api.ts';
import { expect, test } from '../support/stack.ts';

// Marcar o horário de um pedido aprovado (ADR 0026).
test.beforeEach(async ({ stack }) => stack.restart('Gateway')); // zera o limite de requisições

test.describe('Agenda: caminho feliz', () => {
  test('o horário marcado some da lista, e repetir a chave não marca duas vezes', async ({ browser }) => {
    const client = await newClient(browser);
    const studio = await tattooer(browser);
    const orderId = await approvedOrder(client, studio);
    const [startsAt] = await freeSlots(client, orderId);
    const headers = { 'Idempotency-Key': crypto.randomUUID() };

    const first = await book(client, orderId, startsAt, pdf, headers);
    const again = await book(client, orderId, startsAt, pdf, headers);

    expect([first.status(), again.status()]).toEqual([200, 200]);
    expect((await again.json()).booking.id).toBe((await first.json()).booking.id);
    expect(await statusOf(client, orderId)).toBe('EmAnalise');

    const other = await approvedOrder(client, studio);
    expect(await freeSlots(client, other)).not.toContain(startsAt);
  });
});

test.describe('Agenda: casos de borda', () => {
  test('de cinco envios simultâneos para o mesmo horário, só um é aceito', async ({ browser }, info) => {
    const client = await newClient(browser);
    const studio = await tattooer(browser);
    const orders: string[] = [];
    for (let i = 0; i < 5; i++) orders.push(await approvedOrder(client, studio));
    const [startsAt] = await freeSlots(client, orders[0]);

    const statuses = await Promise.all(orders.map((id) => book(client, id, startsAt).then((r) => r.status())));

    await info.attach('respostas', { body: JSON.stringify(statuses), contentType: 'application/json' });
    expect(statuses.filter((s) => s === 200)).toHaveLength(1);
    expect(statuses.filter((s) => s === 409)).toHaveLength(4);
  });

  test('um horário fora da agenda é recusado, e a mesma chave com outros dados também', async ({ browser }) => {
    const client = await newClient(browser);
    const studio = await tattooer(browser);
    const orderId = await approvedOrder(client, studio);
    const [first, second] = await freeSlots(client, orderId);

    expect((await book(client, orderId, '2099-01-05T03:00:00-03:00')).status()).toBe(409);
    const headers = { 'Idempotency-Key': crypto.randomUUID() };
    expect((await book(client, orderId, first, pdf, headers)).status()).toBe(200);
    expect((await book(client, orderId, second, pdf, headers)).status()).toBe(422);
  });
});

test.describe('Agenda: expiração', () => {
  test.beforeAll(async ({ stack }) => {
    process.env.Bookings__ExpirationInterval = '00:00:01';
    await stack.restart('Booking');
  });
  test.afterAll(async ({ stack }) => {
    delete process.env.Bookings__ExpirationInterval;
    await stack.restart('Booking');
  });

  test('recusado e sem reenvio no prazo, o horário volta a ficar livre e o cliente é avisado', async ({ browser }) => {
    const client = await newClient(browser);
    const studio = await tattooer(browser);
    const { orderId, startsAt, bookingId } = await reserve(client, studio);
    expect((await review(studio, bookingId, 'reject', { text: 'Valor errado.' })).status()).toBe(200);

    // O prazo de reenvio é de 24 horas: o teste o traz para agora.
    sql(`UPDATE bookings SET proof_deadline = now() WHERE id = '${bookingId}'`);

    await expect
      .poll(async () => (await emailsTo(client.page.request, client.email)).map((m) => m.Subject), { timeout: 90_000 })
      .toContain('Seu horário foi liberado');
    expect(await statusOf(client, orderId)).toBe('Aprovado');
    expect(await freeSlots(client, orderId)).toContain(startsAt);
  });
});
