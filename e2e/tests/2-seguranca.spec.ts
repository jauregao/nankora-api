import { login, payload, post } from '../support/api.ts';
import { env, expect, test } from '../support/stack.ts';

test.describe('Segurança', () => {
  test.beforeAll(async ({ stack }) => stack.restart('Gateway'));

  test('um tatuador não vê a reserva de outro', async ({ browser, request }, info) => {
    const created = await post(request, info, '/v1/public/ana/bookings', payload({}, 30_000)); // na primeira página
    expect(created.status).toBe(201);

    for (const user of ['ana', 'bruno'] as const) {
      const context = await browser.newContext({ baseURL: 'http://localhost:5253' });
      const page = await context.newPage();
      await login(page, user);
      await page.goto('/v1/bookings');
      const { items }: { items: { id: string }[] } = JSON.parse(await page.locator('body').innerText());
      expect(items.some((b) => b.id === created.body.id)).toBe(user === 'ana');
      await info.attach(`lista vista por ${user}`, { body: await page.screenshot(), contentType: 'image/png' });
      await context.close();
    }
  });

  test('sem sessão, as rotas protegidas respondem 401', async ({ request }) => {
    expect((await request.get('/v1/bookings')).status()).toBe(401);
    expect((await request.get('/bff/user')).status()).toBe(401);
  });

  test('token ou cookie forjados não abrem a API', async ({ request }) => {
    const forged = await request.get('/v1/bookings', { headers: { Authorization: 'Bearer forjado' } });
    expect(forged.status()).toBe(401);
    const cookie = await request.get('/v1/bookings', { headers: { Cookie: 'nankora.session=forjado' } });
    expect(cookie.status()).toBe(401);
  });

  test('senha errada não cria sessão', async ({ page }) => {
    await page.goto('/bff/login');
    await page.locator('#username').fill('ana');
    await page.locator('#password').fill(`${env.DEV_USER_PASSWORD}-errada`);
    await page.locator('#kc-login').click();

    await expect(page.locator('#username')).toBeVisible();
    expect((await page.request.get('/bff/user')).status()).toBe(401);
  });

  test('a rota interna não passa pelo gateway nem abre sem token', async ({ request }) => {
    const path = '/internal/v1/bookings/00000000-0000-0000-0000-000000000000/contact?tenantId=0f8b6c1e-3a52-4d7e-9b0a-5c2f1e7d4a10';
    expect((await request.get(path)).status()).toBe(404);
    expect((await request.get(`http://localhost:5292${path}`)).status()).toBe(401);
  });

  test('CSRF: alteração com sessão aberta exige o cabeçalho X-CSRF', async ({ page }) => {
    await login(page, 'ana');

    expect((await page.request.post('/v1/bookings')).status()).toBe(403);
    // Com o cabeçalho a requisição passa da proteção; 405 porque a rota só aceita GET.
    expect((await page.request.post('/v1/bookings', { headers: { 'X-CSRF': '1' } })).status()).toBe(405);
  });

  test('o login não redireciona para outro site', async ({ page }) => {
    await page.goto('/bff/login?returnUrl=//example.com');
    await page.locator('#username').fill('ana');
    await page.locator('#password').fill(env.DEV_USER_PASSWORD);
    await page.locator('#kc-login').click();

    await page.waitForURL('**/bff/user');
    expect(new URL(page.url()).host).toBe('localhost:5253');
  });

  test('logout com sid de outra pessoa é recusado', async ({ page }) => {
    await login(page, 'ana');

    expect((await page.request.get('/bff/logout?sid=outro')).status()).toBe(400);
    expect((await page.request.get('/bff/user')).status()).toBe(200);
  });
});

test.describe('Segurança: limite de requisições', () => {
  // O contador fica na memória do gateway: reiniciar antes e depois isola este teste.
  test.beforeAll(async ({ stack }) => stack.restart('Gateway'));
  test.afterAll(async ({ stack }) => stack.restart('Gateway'));

  test('a 31ª chamada pública no mesmo minuto recebe 429', async ({ request }, info) => {
    const statuses: number[] = [];
    for (let i = 0; i < 31; i++) {
      statuses.push((await request.post('/v1/public/nao-existe/bookings', { data: payload() })).status());
    }
    await info.attach('respostas', { body: JSON.stringify(statuses), contentType: 'application/json' });

    expect(statuses.slice(0, 30).every((s) => s === 404)).toBe(true);
    expect(statuses[30]).toBe(429);
  });
});
