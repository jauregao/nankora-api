import { login, mailpit, payload, post, waitForEmail } from '../support/api.ts';
import { expect, test } from '../support/stack.ts';

test.describe('Caminho feliz', () => {
  test.beforeAll(async ({ stack }) => stack.restart('Gateway'));

  test('cliente reserva, recebe o e-mail e o tatuador vê a reserva depois do login', async ({ page, request }, info) => {
    const data = payload({ clientName: 'João Conceição' }, 30_000); // bem à frente: fica na primeira página

    const created = await post(request, info, '/v1/public/ana/bookings', data);
    expect(created.status).toBe(201);
    expect(created.body.status).toBe('AguardandoComprovante');

    const email = await waitForEmail(request, data.clientEmail);
    expect(email.Subject).toBe('Recebemos seu pedido de reserva');
    await page.goto(`${mailpit}/view/${email.ID}`);
    await expect(page.getByText('Olá, João Conceição.').first()).toBeVisible();
    await expect(page.getByText(/com Ana Tattoo .* às 14:00/).first()).toBeVisible();
    await page.screenshot({ path: info.outputPath('email.png'), fullPage: true });
    await info.attach('e-mail recebido', { path: info.outputPath('email.png'), contentType: 'image/png' });

    await login(page, 'ana');
    await expect(page.locator('body')).toContainText('"name":"ana"');
    await page.goto('/v1/bookings');
    await expect(page.locator('body')).toContainText(created.body.id);
    await info.attach('reservas da ana no navegador', { body: await page.screenshot(), contentType: 'image/png' });
  });

  test('sessão fica em cookie HttpOnly, sem token visível para o JavaScript', async ({ page, context }) => {
    await login(page, 'ana');

    const session = (await context.cookies()).filter((c) => c.name.startsWith('nankora.session'));
    expect(session.length).toBeGreaterThan(0);
    expect(session.every((c) => c.httpOnly)).toBe(true);
    expect(await page.evaluate(() => document.cookie + JSON.stringify(localStorage))).not.toContain('nankora.session');
    expect(await page.locator('body').innerText()).not.toContain('access_token');
  });

  test('logout encerra a sessão', async ({ page }) => {
    await login(page, 'ana');
    const user = await (await page.request.get('/bff/user')).json();

    await page.goto(user.logoutUrl);

    await expect.poll(async () => (await page.request.get('/bff/user')).status()).toBe(401);
    await page.goto('/bff/login');
    await expect(page.locator('#username')).toBeVisible(); // o Keycloak também saiu: pede a senha de novo
  });
});
