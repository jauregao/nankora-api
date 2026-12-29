import { login } from '../support/api.ts';
import { expect, test } from '../support/stack.ts';

test.describe('Caminho feliz', () => {
  test.beforeAll(async ({ stack }) => stack.restart('Gateway'));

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
