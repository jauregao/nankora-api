import { createOrder, csrf, newClient, tattooer } from '../support/agenda.ts';
import { login, mailpit, waitForEmail } from '../support/api.ts';
import { env, expect, test } from '../support/stack.ts';

// Os interruptores das configurações (ADR 0031): chat da página e e-mails do tatuador.
test.use({ baseURL: 'http://nankora.localhost:4200', locale: 'pt-BR', timezoneId: 'America/Sao_Paulo' });

const api = 'http://localhost:5253';
const standard = {
  chatEnabled: true,
  emails: { newOrder: true, proofSubmitted: true, proofReminder: true, changes: true, agendaSummary: false },
};

test.beforeEach(async ({ stack }) => {
  await stack.start('Web');
  await stack.restart('Gateway'); // zera o limite de requisições
});

// A `ana` é usada pelos outros testes: volta tudo ao padrão.
test.afterEach(async ({ browser }) => {
  const studio = await tattooer(browser);
  const response = await studio.request.put('/v1/studio/preferences', { headers: csrf, data: standard });
  expect(response.status()).toBe(200);
  await studio.context().close();
});

test('o tatuador desliga o chat e o aviso de pedido novo, e os dois passam a valer', async ({ page, browser }, info) => {
  test.setTimeout(180_000);
  await page.goto('/painel/configuracoes');
  await page.getByRole('link', { name: 'Entrar' }).click();
  await page.locator('#username').fill('ana');
  await page.locator('#password').fill(env.DEV_USER_PASSWORD);
  await page.locator('#kc-login').click();

  for (const name of ['Chat na minha página', 'Pedido novo']) {
    const toggle = page.getByRole('switch', { name });
    await expect(toggle).toBeChecked();
    const saved = page.waitForResponse((r) => r.url().endsWith('/v1/studio/preferences') && r.request().method() === 'PUT');
    await toggle.click();
    expect((await saved).status()).toBe(200);
  }
  await page.reload();
  await expect(page.getByRole('switch', { name: 'Chat na minha página' })).not.toBeChecked();
  await expect(page.getByRole('switch', { name: 'Pedido novo' })).not.toBeChecked();
  await info.attach('configurações', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });

  // Na página e no formulário, nada de chat; o endereço dele leva ao formulário.
  const visitor = await (await browser.newContext({ baseURL: 'http://nankora.localhost:4200', locale: 'pt-BR' })).newPage();
  await visitor.goto('http://ana.nankora.localhost:4200');
  await expect(visitor.getByRole('link', { name: 'Pedir orçamento' }).first()).toBeVisible();
  await expect(visitor.getByRole('link', { name: 'Conversar sobre a ideia' })).toHaveCount(0);
  await info.attach('página sem chat', { body: await visitor.screenshot({ fullPage: true }), contentType: 'image/png' });
  await visitor.goto('/pedir/ana/chat');
  await visitor.waitForURL('http://ana.nankora.localhost:4200/pedir/ana');
  await expect(visitor.getByRole('link', { name: 'Prefiro conversar' })).toHaveCount(0);

  const client = await newClient(browser);
  const message = { messages: [{ role: 'user', content: 'Oi' }] };
  const refused = await client.page.request.post(`${api}/v1/public/ana/chat`, { data: message, headers: csrf });
  expect(refused.status()).toBe(404);

  // O cliente recebe o dele; o da tatuadora, que sairia antes, não sai.
  const name = `Lia ${Date.now()}`;
  expect((await createOrder(client, {}, { clientName: name })).status()).toBe(201);
  await waitForEmail(client.page.request, client.email);
  await expect
    .poll(async () => {
      const found = await client.page.request.get(`${mailpit}/api/v1/search`, { params: { query: `to:${client.email} "Recebemos seu pedido"` } });
      return (await found.json()).messages.length;
    }, { timeout: 90_000 })
    .toBeGreaterThan(0);
  const studioMail = await client.page.request.get(`${mailpit}/api/v1/search`, { params: { query: `to:ana@nankora.test "${name}"` } });
  expect((await studioMail.json()).messages).toEqual([]);
});

test('com o chat desligado, a dona do estúdio ainda testa o assistente', async ({ page }) => {
  await login(page, 'ana');
  const off = await page.request.put(`${api}/v1/studio/preferences`, { headers: csrf, data: { ...standard, chatEnabled: false } });
  expect(off.status()).toBe(200);

  const message = { messages: [{ role: 'user', content: 'Oi' }] };
  const own = await page.request.post(`${api}/v1/public/ana/chat`, { data: message, headers: csrf });

  // Sem a chave do modelo o Assistant responde 503; o que importa é não recusar quem é do estúdio.
  expect(own.status()).not.toBe(404);
});
