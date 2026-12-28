import { emailsTo, payload, post, waitForEmail } from '../support/api.ts';
import { expect, test } from '../support/stack.ts';

const url = '/v1/public/ana/bookings';

test.beforeEach(async ({ stack }) => stack.restart('Gateway')); // zera o limite de requisições

test.describe('Agenda: caminho feliz', () => {
  test('quem repete o pedido com a mesma Idempotency-Key recebe a mesma reserva e um e-mail só', async ({ request }, info) => {
    const data = payload();
    const headers = { 'Idempotency-Key': crypto.randomUUID() };

    const first = await post(request, info, url, data, headers);
    const again = await post(request, info, url, data, headers);

    expect([first.status, again.status]).toEqual([201, 201]);
    expect(again.body.id).toBe(first.body.id);
    await waitForEmail(request, data.clientEmail);
    expect(await emailsTo(request, data.clientEmail)).toHaveLength(1);
  });
});

test.describe('Agenda: casos de borda', () => {
  test('de dez pedidos simultâneos no mesmo horário, só um é aceito', async ({ request }, info) => {
    const data = payload();

    const statuses = await Promise.all(
      Array.from({ length: 10 }, () => request.post(url, { data }).then((r) => r.status())),
    );

    await info.attach('respostas', { body: JSON.stringify(statuses), contentType: 'application/json' });
    expect(statuses.filter((s) => s === 201)).toHaveLength(1);
    expect(statuses.filter((s) => s === 409)).toHaveLength(9);
  });

  test('horário sem fuso é recusado em vez de assumir o fuso do servidor', async ({ request }, info) => {
    const response = await post(request, info, url, payload({ startsAt: '2090-01-01T14:00:00' }));

    expect(response.status).toBe(400);
    expect(Object.keys(response.body.errors)).toContain('startsAt');
  });

  test('a mesma chave com outros dados é recusada', async ({ request }, info) => {
    const headers = { 'Idempotency-Key': crypto.randomUUID() };
    expect((await post(request, info, url, payload(), headers)).status).toBe(201);

    expect((await post(request, info, url, payload(), headers)).status).toBe(422);
  });

  test.fixme('intervalo de limpeza entre sessões ainda não é reservado (ADR 0006)', async () => {});
});

test.describe('Agenda: expiração', () => {
  // Prazo de segundos em vez de 2 horas, só enquanto este teste roda.
  test.beforeAll(async ({ stack }) => {
    process.env.Bookings__ProofDeadline = '00:00:05';
    process.env.Bookings__ExpirationInterval = '00:00:01';
    await stack.restart('Booking');
  });
  test.afterAll(async ({ stack }) => {
    delete process.env.Bookings__ProofDeadline;
    delete process.env.Bookings__ExpirationInterval;
    await stack.restart('Booking');
  });

  test('sem comprovante no prazo, o cliente é avisado e o horário volta a ficar livre', async ({ request }, info) => {
    const data = payload();
    expect((await post(request, info, url, data)).status).toBe(201);
    expect((await post(request, info, url, data)).status).toBe(409);

    await expect
      .poll(async () => (await emailsTo(request, data.clientEmail)).map((m) => m.Subject), { timeout: 90_000 })
      .toContain('Seu pedido de reserva expirou');

    expect((await post(request, info, url, { ...data, clientEmail: `outro-${data.clientEmail}` })).status).toBe(201);
  });
});

test.describe('Agenda: telas', () => {
  test('o formulário avisa que o horário não está mais disponível e mantém o que foi digitado', async ({ page, stack }, info) => {
    await stack.start('Web');
    const start = new Date(Date.UTC(2200, 0, 1 + Math.floor(Math.random() * 300), 14)).toISOString().slice(0, 16);
    const reserve = async () => {
      await page.goto('http://ana.localhost:4200');
      await page.getByLabel('Nome').fill('Cliente Agenda');
      await page.getByLabel('E-mail').fill('agenda@nankora.test');
      await page.getByLabel('Início').fill(start);
      await page.getByRole('button', { name: 'Reservar' }).click();
    };

    await reserve();
    await expect(page.getByRole('status')).toContainText('Pedido registrado');
    await reserve();

    await expect(page.getByRole('alert')).toContainText('não está mais disponível');
    await expect(page.getByLabel('Nome')).toHaveValue('Cliente Agenda');
    await info.attach('horário ocupado', { body: await page.screenshot(), contentType: 'image/png' });
  });
});
