import { mailpit, waitForEmail } from '../support/api.ts';
import { fillSignup, confirmEmail, createStudio, invite, linkSentTo, newEmail, register, slugOf } from '../support/cadastro.ts';
import { expect, test } from '../support/stack.ts';

// Home, cadastro com confirmação de e-mail, conta de cliente, estúdio criado pelo botão e recuperação de senha.
test.use({ baseURL: 'http://nankora.localhost:4200', locale: 'pt-BR' });

test.beforeEach(async ({ stack }) => {
  await stack.start('Web');
});

test.describe('Cadastro: caminho feliz', () => {
  test('a home apresenta o produto e leva ao cadastro', async ({ page }, info) => {
    await page.goto('/');
    await expect(page.getByRole('heading', { name: 'Sua agenda não é um direct' })).toBeVisible();
    await expect(page.getByText('R$ 49,90')).toBeVisible();
    await expect(page.getByText('R$ 49,90')).toBeVisible();
    await info.attach('home', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });

    await page.getByRole('link', { name: 'Criar conta', exact: true }).click();

    await expect(page.locator('#firstName')).toBeVisible();
    await info.attach('cadastro', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });
  });

  test('cadastrar e confirmar o e-mail não cria estúdio; o botão cria um só', async ({ page, request }, info) => {
    const email = newEmail();
    const creations: number[] = [];
    page.on('response', (r) => {
      if (r.request().method() === 'PUT' && r.url().endsWith('/v1/studio/me')) creations.push(r.status());
    });

    await register(page, email);
    await expect(page.getByRole('heading', { name: 'Confirme seu e-mail' })).toBeVisible();
    await info.attach('confirme o e-mail', { body: await page.screenshot(), contentType: 'image/png' });
    await confirmEmail(page, request, email);

    await expect(page.getByRole('heading', { name: 'Você ainda não tem estúdio' })).toBeVisible();
    await info.attach('sem estúdio', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });
    expect(creations).toEqual([]);
    await createStudio(page);
    await expect(page.getByRole('heading', { name: 'Seu estúdio' })).toBeVisible();
    await expect(page.getByLabel('Endereço da sua página')).toHaveValue(slugOf(email));
    await info.attach('painel novo', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });
    await page.reload();
    await expect(page.getByRole('heading', { name: 'Seu estúdio' })).toBeVisible();
    expect(creations).toEqual([201]);
    // A página só vai ao ar depois do formulário de liberação (11-liberacao).
    expect((await request.get(`/v1/public/${slugOf(email)}`)).status()).toBe(404);
  });

  test('quem esqueceu a senha cria outra pelo e-mail e entra', async ({ page, request, browser }) => {
    const email = newEmail();
    await register(page, email);
    await confirmEmail(page, request, email);
    await request.delete(`${mailpit}/api/v1/search?query=${encodeURIComponent(`to:${email}`)}`);

    const other = await (await browser.newContext({ baseURL: 'http://nankora.localhost:4200', locale: 'pt-BR' })).newPage();
    await other.goto('/login?returnUrl=/painel');
    await other.locator('a[href*="reset-credentials"]').click();
    await other.locator('#username').fill(email);
    await other.locator('[type=submit]').click();
    await other.goto(await linkSentTo(request, email));
    await other.locator('#password-new').fill('outra-senha-de-teste');
    await other.locator('#password-confirm').fill('outra-senha-de-teste');
    await other.locator('[type=submit]').click();

    await other.waitForURL('http://nankora.localhost:4200/painel');
    await expect(other.getByRole('heading', { name: 'Você ainda não tem estúdio' })).toBeVisible();
    await other.context().close();
  });
});

test.describe('Cadastro: conta de cliente', () => {
  test('pede login para conversar, cria a conta, volta ao chat e não vira tatuador', async ({ page, request }, info) => {
    const email = newEmail();
    invite(email); // convidado ou não, o cadastro não cria estúdio
    await page.goto('http://ana.nankora.localhost:4200/');
    await page.getByRole('link', { name: 'Conversar sobre a ideia' }).click();
    await expect(page.getByRole('heading', { name: 'Entre para conversar' })).toBeVisible();
    await info.attach('chat pede login', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });

    await page.getByRole('link', { name: 'Criar conta', exact: true }).click();
    await fillSignup(page, email, 'Caio');
    await expect(page.getByRole('heading', { name: 'Confirme seu e-mail' })).toBeVisible();
    await page.goto(await linkSentTo(request, email));

    await page.waitForURL('http://ana.nankora.localhost:4200/pedir/ana/chat');
    await expect(page.getByLabel('Sua mensagem')).toBeVisible();
    const user = await (await page.request.get('/bff/user')).json();
    expect(user.roles ?? []).not.toContain('tatuador');
    expect((await page.request.get('/v1/studio/me')).status()).toBe(403);
    expect((await request.get(`/v1/public/${slugOf(email)}`)).status()).toBe(404);
  });

  test('o cadastro abre com o e-mail que a pessoa já tinha digitado', async ({ page }) => {
    const email = newEmail();
    await page.goto(`/bff/register?returnUrl=/pedir/ana&login_hint=${encodeURIComponent(email)}`);

    await expect(page.locator('#email')).toHaveValue(email);
  });
});

test.describe('Cadastro: segurança', () => {
  test('sem confirmar o e-mail não há sessão nem estúdio', async ({ page, request }) => {
    const email = newEmail();
    await register(page, email);
    await waitForEmail(request, email);

    expect((await page.request.get('/bff/user')).status()).toBe(401);
    expect((await request.get(`/v1/public/${slugOf(email)}`)).status()).toBe(404);
  });

  test('sem sessão, criar estúdio responde 401', async ({ request }) => {
    expect((await request.put('/v1/studio/me')).status()).toBe(401);
  });
});

test.describe('Cadastro: casos de borda', () => {
  test('senha curta e e-mail já usado são recusados na tela', async ({ page, request, context }, info) => {
    const email = newEmail();
    invite(email);
    await page.goto('/register');
    await fillSignup(page, email, 'Rafa', '123');
    await expect(page.getByText('Faltam 5 caracteres.')).toBeVisible();
    expect((await page.request.get('/bff/user')).status()).toBe(401);

    await context.clearCookies();
    await register(page, 'ana@nankora.test');
    await expect(page.locator('#email')).toHaveAttribute('aria-invalid', 'true');
    await info.attach('e-mail já usado', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });
  });

  test('termos e privacidade abrem sem login e a home cabe no celular', async ({ page }, info) => {
    await page.setViewportSize({ width: 360, height: 740 });
    await page.goto('/');
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(360);
    await info.attach('home no celular', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });

    await page.getByRole('link', { name: 'Termos de uso' }).click();
    await expect(page.getByRole('heading', { name: 'Termos de uso' })).toBeVisible();
    await page.getByRole('navigation', { name: 'Documentos' }).getByRole('link', { name: 'Privacidade' }).click();
    await expect(page.getByRole('heading', { name: 'Política de privacidade' })).toBeVisible();
  });

  test.fixme('entrar com Google: falta a credencial OAuth', async () => {});
});
