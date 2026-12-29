import { createOrder, newClient } from '../support/agenda.ts';
import { emailsTo, mailpit, waitForEmail } from '../support/api.ts';
import { expect, test } from '../support/stack.ts';

// O cadastro já manda um e-mail ao cliente: o que se espera aqui é o do pedido.
const received = 'Recebemos seu pedido de orçamento';

test.describe('Falhas', () => {
  test.beforeEach(async ({ stack }) => stack.restart('Gateway'));

  test('Notification desligado: o pedido é aceito e o e-mail sai quando ele volta', async ({ browser, stack }, info) => {
    const client = await newClient(browser);
    const subjects = () => emailsTo(client.page.request, client.email).then((all) => all.map((m) => m.Subject));
    await stack.stop('Notification');
    try {
      expect((await createOrder(client)).status()).toBe(201);
      await client.page.waitForTimeout(5_000);
      expect(await subjects()).not.toContain(received);
    } finally {
      await stack.start('Notification');
    }

    await expect.poll(subjects, { timeout: 90_000 }).toContain(received);
    const email = (await emailsTo(client.page.request, client.email)).find((m) => m.Subject === received)!;
    await client.page.goto(`${mailpit}/view/${email.ID}`);
    await expect(client.page.getByText(client.email).first()).toBeVisible();
  });

  test('Kafka parado: o pedido é aceito e o evento sai do outbox quando ele volta', async ({ browser, stack }) => {
    const client = await newClient(browser);
    const subjects = () => emailsTo(client.page.request, client.email).then((all) => all.map((m) => m.Subject));
    stack.compose('stop', 'kafka');
    try {
      expect((await createOrder(client)).status()).toBe(201);
      await client.page.waitForTimeout(5_000);
      expect(await subjects()).not.toContain(received);
    } finally {
      stack.compose('start', 'kafka');
    }

    await expect.poll(subjects, { timeout: 90_000 }).toContain(received);
  });

  test('servidor de e-mail fora do ar por alguns segundos: o envio é tentado de novo', async ({ browser, stack }) => {
    const client = await newClient(browser);
    stack.compose('stop', 'mailpit');
    try {
      expect((await createOrder(client)).status()).toBe(201);
      await client.page.waitForTimeout(3_000);
    } finally {
      stack.compose('start', 'mailpit');
    }

    // O Mailpit volta vazio ou não, conforme o contêiner: o que importa é o e-mail do pedido chegar.
    await waitForEmail(client.page.request, client.email);
    await expect
      .poll(() => emailsTo(client.page.request, client.email).then((all) => all.map((m) => m.Subject), () => []), { timeout: 90_000 })
      .toContain(received);
  });
});
