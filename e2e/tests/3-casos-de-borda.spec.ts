import { emailsTo, mailpit, payload, post, uniqueEmail, waitForEmail } from '../support/api.ts';
import { expect, test } from '../support/stack.ts';

const url = '/v1/public/ana/bookings';
const at = (ms: number) => new Date(ms).toISOString();
const future = Date.now() + 30 * 86_400_000;
const hour = 3_600_000;

test.describe('Casos de borda', () => {
  // Cada teste começa com o limite de requisições zerado.
  test.beforeEach(async ({ stack }) => stack.restart('Gateway'));

  const invalid: [string, Record<string, unknown>, string][] = [
    ['nome vazio', { clientName: '   ' }, 'clientName'],
    ['nome com 121 caracteres', { clientName: 'a'.repeat(121) }, 'clientName'],
    ['nome com quebra de linha', { clientName: 'Cliente\n\nClique em http://golpe.example' }, 'clientName'],
    ['e-mail sem arroba', { clientEmail: 'cliente.nankora.test' }, 'clientEmail'],
    ['e-mail no formato "Nome <endereço>"', { clientEmail: 'Outra Pessoa <x@nankora.test>' }, 'clientEmail'],
    ['dois e-mails juntos', { clientEmail: 'a@nankora.test, b@nankora.test' }, 'clientEmail'],
    ['horário no passado', { startsAt: at(Date.now() - hour) }, 'startsAt'],
    ['fim igual ao início', { startsAt: at(future), endsAt: at(future) }, 'endsAt'],
    ['fim antes do início', { startsAt: at(future), endsAt: at(future - hour) }, 'endsAt'],
    ['duração acima de 12 horas', { startsAt: at(future), endsAt: at(future + 12 * hour + 1000) }, 'endsAt'],
  ];

  for (const [name, overrides, field] of invalid) {
    test(`recusa ${name}`, async ({ request }, info) => {
      const response = await post(request, info, url, payload(overrides));

      expect(response.status).toBe(400);
      expect(Object.keys(response.body.errors)).toContain(field);
    });
  }

  test('aceita os limites exatos: nome com 120 caracteres e 12 horas de duração', async ({ request }, info) => {
    const data = payload({ clientName: 'a'.repeat(120) }, 40, 12);

    expect((await post(request, info, url, data)).status).toBe(201);
  });

  test('converte o fuso informado para UTC e escreve o e-mail no horário do tatuador', async ({ page, request }, info) => {
    const data = payload({ startsAt: '2027-06-15T10:00:00+02:00', endsAt: '2027-06-15T12:00:00+02:00' });

    const created = await post(request, info, url, data);
    expect(created.body.startsAt).toBe('2027-06-15T08:00:00+00:00');

    const email = await waitForEmail(request, data.clientEmail);
    await page.goto(`${mailpit}/view/${email.ID}`);
    await expect(page.getByText(/15\/06\/2027 às 05:00/).first()).toBeVisible();
  });

  test('corpo que não é JSON válido recebe 400', async ({ request }) => {
    const response = await request.post(url, {
      data: Buffer.from('{quebrado'),
      headers: { 'Content-Type': 'application/json' },
    });
    expect(response.status()).toBe(400);
  });

  test('tatuador inexistente recebe 404 e nenhum e-mail', async ({ request }, info) => {
    const email = uniqueEmail();

    expect((await post(request, info, '/v1/public/ninguem/bookings', payload({ clientEmail: email }))).status).toBe(404);
    expect(await emailsTo(request, email)).toHaveLength(0);
  });

  // Limitações conhecidas: aparecem no relatório como não implementadas, para não parecerem cobertas.
  test.fixme('duas reservas no mesmo horário: só uma é aceita (fase Reserva, ADR 0006)', async () => {});
  test.fixme('envio repetido com a mesma Idempotency-Key cria uma reserva só (fase Reserva, ADR 0011)', async () => {});
  test.fixme('horário sem fuso é recusado em vez de assumir o fuso do servidor', async () => {});
});
