import { emailsTo, mailpit, payload, post, waitForEmail } from '../support/api.ts';
import { expect, test } from '../support/stack.ts';

const url = '/v1/public/ana/bookings';

test.describe('Falhas', () => {
  test.beforeAll(async ({ stack }) => stack.restart('Gateway'));

  test('Notification desligado: a reserva é aceita e o e-mail sai quando ele volta', async ({ page, request, stack }, info) => {
    const data = payload();
    await stack.stop('Notification');
    try {
      expect((await post(request, info, url, data)).status).toBe(201);
      await page.waitForTimeout(5_000);
      expect(await emailsTo(request, data.clientEmail)).toHaveLength(0);
    } finally {
      await stack.start('Notification');
    }

    const email = await waitForEmail(request, data.clientEmail);
    await page.goto(`${mailpit}/view/${email.ID}`);
    await expect(page.getByText(data.clientEmail).first()).toBeVisible();
  });

  test('Kafka parado: a reserva é aceita e o evento sai do outbox quando ele volta', async ({ page, request, stack }, info) => {
    const data = payload();
    stack.compose('stop', 'kafka');
    try {
      expect((await post(request, info, url, data)).status).toBe(201);
      await page.waitForTimeout(5_000);
      expect(await emailsTo(request, data.clientEmail)).toHaveLength(0);
    } finally {
      stack.compose('start', 'kafka');
    }

    await waitForEmail(request, data.clientEmail);
  });

  test('servidor de e-mail fora do ar por alguns segundos: o envio é tentado de novo', async ({ page, request, stack }, info) => {
    const data = payload();
    stack.compose('stop', 'mailpit');
    try {
      expect((await post(request, info, url, data)).status).toBe(201);
      await page.waitForTimeout(3_000);
    } finally {
      stack.compose('start', 'mailpit');
    }

    await waitForEmail(request, data.clientEmail);
  });
});
