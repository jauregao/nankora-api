import type { Browser, Page } from '@playwright/test';
import { createOrder, newClient, seedBookings } from '../support/agenda.ts';
import { env, expect, test } from '../support/stack.ts';

// Pelas telas do nankora-web, servidas pelo Angular com o proxy para o gateway.
test.use({ baseURL: 'http://nankora.localhost:4200', timezoneId: 'America/Sao_Paulo', locale: 'pt-BR' });

/** A página de cada tatuador mora no próprio subdomínio. */
const ana = 'http://ana.nankora.localhost:4200';

async function signIn(page: Page, user: 'ana' | 'bruno') {
  await page.goto('/painel');
  await page.getByRole('link', { name: 'Entrar' }).click();
  await page.locator('#username').fill(user);
  await page.locator('#password').fill(env.DEV_USER_PASSWORD);
  await page.locator('#kc-login').click();
  await page.waitForURL('http://nankora.localhost:4200/painel');
  await expect(page.getByRole('link', { name: 'Sair' })).toBeVisible();
}

/** Guarda os erros de JavaScript da página para conferir no fim. */
function javascriptErrors(page: Page) {
  const errors: string[] = [];
  page.on('pageerror', (error) => errors.push(error.message));
  return errors;
}

test.beforeEach(async ({ stack }) => {
  await stack.start('Web');
  await stack.restart('Gateway'); // zera o limite de requisições
});

test.describe('Telas: caminho feliz', () => {
  test('o pedido aparece no painel, e sair encerra a sessão', async ({ page, browser }, info) => {
    const errors = javascriptErrors(page);
    const idea = await newOrder(browser, 'Maria Antônia');

    await signIn(page, 'ana');
    await expect(page.getByRole('heading', { name: /^Oi, / })).toBeVisible();
    await page.getByRole('link', { name: /^Orçamentos/ }).first().click();
    await expect(page.getByRole('link', { name: idea })).toContainText('Novo · para responder');
    await info.attach('painel da ana', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });

    await page.getByRole('link', { name: 'Sair' }).first().click();
    await page.waitForURL('http://nankora.localhost:4200/tatuador');
    await page.goto('/painel');
    await expect(page.getByRole('link', { name: 'Entrar' })).toBeVisible();
    expect(errors).toEqual([]);
  });
});

test.describe('Telas: segurança', () => {
  test('um tatuador não vê no painel o pedido de outro', async ({ page, browser }, info) => {
    const idea = await newOrder(browser, 'Só da Ana');

    await signIn(page, 'bruno');
    await page.goto('/painel/orcamentos');
    await expect(page.getByRole('heading', { name: 'Orçamentos' })).toBeVisible();
    await expect(page.getByText(idea)).toHaveCount(0);
    await info.attach('painel do bruno', { body: await page.screenshot(), contentType: 'image/png' });
  });

  test('sem sessão, o painel só oferece o login e não mostra pedidos', async ({ page }) => {
    await page.goto('/painel/orcamentos');

    await expect(page.getByRole('link', { name: 'Entrar' })).toBeVisible();
    await expect(page.locator('main ul li')).toHaveCount(0);
  });

  test('nome com HTML aparece como texto no painel e não é executado', async ({ page, browser }, info) => {
    let dialogs = 0;
    page.on('dialog', (dialog) => { dialogs++; void dialog.dismiss(); });
    const name = '<img src=x onerror=alert(1)>';
    const idea = await newOrder(browser, name);

    await signIn(page, 'ana');
    await page.goto('/painel/orcamentos');

    await expect(page.getByRole('link', { name: idea })).toContainText(name);
    await expect(page.locator('main ul img')).toHaveCount(0);
    expect(dialogs).toBe(0);
    await info.attach('HTML como texto', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });
  });

  test('o login iniciado pelo front não leva a outro site', async ({ page }) => {
    await page.goto('/bff/login?returnUrl=https://example.com');
    await page.locator('#username').fill('ana');
    await page.locator('#password').fill(env.DEV_USER_PASSWORD);
    await page.locator('#kc-login').click();

    await page.waitForURL('http://nankora.localhost:4200/bff/user');
  });
});

test.describe('Telas: casos de borda', () => {
  test('tatuador inexistente mostra "não encontrado"', async ({ page }) => {
    await page.goto('http://ninguem.nankora.localhost:4200');

    await expect(page.getByRole('heading', { name: 'Este estúdio não existe' })).toBeVisible();
    await expect(page.getByRole('link', { name: 'Pedir orçamento' })).toHaveCount(0);
  });

  test('endereço que não existe avisa e leva à página do tatuador, que leva ao pedido', async ({ page }) => {
    const errors = javascriptErrors(page);
    await page.goto(`${ana}/nada/aqui`);
    await expect(page.getByRole('heading', { name: 'Página não encontrada' })).toBeVisible();
    await page.getByRole('link', { name: 'Ver a página do estúdio' }).click();

    await expect(page.getByRole('link', { name: 'Pedir orçamento' }).first()).toHaveAttribute('href', '/pedir/ana');
    expect(errors).toEqual([]);
  });

  test.fixme('o painel mostra os horários no fuso do tatuador, e não no do navegador', async () => {});
});

test.describe('Telas: falhas', () => {
  test('com o Booking fora do ar, o painel logado avisa que não carregou', async ({ page, stack }) => {
    await signIn(page, 'ana');
    await stack.stop('Booking');
    try {
      await page.reload();
      await expect(page.getByRole('alert')).toContainText('Não foi possível carregar');
    } finally {
      await stack.start('Booking');
    }
  });

  test('com o gateway fora do ar, o painel avisa em vez de ficar em branco', async ({ page, stack }) => {
    await stack.stop('Gateway');
    try {
      await page.goto('/painel');
      await expect(page.getByRole('alert')).toContainText('Não foi possível carregar');
    } finally {
      await stack.start('Gateway');
    }
  });
});

/** Um pedido novo à `ana`, pela API. Devolve a ideia, que dá nome à linha da lista. */
async function newOrder(browser: Browser, clientName: string): Promise<string> {
  const client = await newClient(browser);
  const response = await createOrder(client, {}, { clientName });
  expect(response.status()).toBe(201);
  const { idea } = await response.json();
  await client.page.context().close();
  return idea;
}

/** A lista em duas páginas, respondida pelo teste: criar 21 pedidos passaria do limite por cliente. */
async function twoPages(page: Page) {
  const calls: number[] = [];
  await page.route('**/v1/studio/orders?page=*', async (route) => {
    const number = Number(new URL(route.request().url()).searchParams.get('page'));
    calls.push(number);
    await new Promise((resolve) => setTimeout(resolve, 500));
    const items = Array.from({ length: number === 1 ? 20 : 1 }, (_, i) => ({
      id: `${number}-${i}`,
      clientName: `Cliente ${number}-${i}`,
      idea: `Ideia ${number}-${i}`,
      bodyPart: 'braco',
      widthCm: 10,
      heightCm: 10,
      minPrice: 100,
      maxPrice: 200,
      price: null,
      status: 'Enviado',
      booking: null,
      history: [],
    }));
    await route.fulfill({ json: { items, page: number, hasNext: number === 1, counts: { Enviado: 21 } } });
  });
  return calls;
}

test.describe('Paginação: caminho feliz', () => {
  test('vai e volta, e o clique duplo pede uma vez só', async ({ page }, info) => {
    await signIn(page, 'ana');
    const calls = await twoPages(page);
    await page.goto('/painel/orcamentos');
    const rows = page.locator('main ul li');
    await expect(rows).toHaveCount(20);
    await expect(page.getByRole('button', { name: 'Anterior' })).toBeDisabled();

    const before = calls.length;
    await page.getByRole('button', { name: 'Próxima' }).dblclick();
    await expect(page.getByText('Página 2')).toBeVisible();
    await expect(rows).toHaveCount(1);
    expect(calls.slice(before).filter((n) => n === 2)).toHaveLength(1);
    await info.attach('segunda página', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });

    await page.getByRole('button', { name: 'Anterior' }).click();
    await expect(rows).toHaveCount(20);
  });
});

test.describe('Paginação: segurança', () => {
  test('o outro tatuador não vê a reserva em nenhuma página, nem pedindo o tenant na URL', async ({ page }) => {
    const [id] = seedBookings(['Só da Ana'], 400_000);

    await signIn(page, 'bruno');
    for (let number = 1, more = true; more; number++) {
      const url = `/v1/bookings?page=${number}&tenantId=0f8b6c1e-3a52-4d7e-9b0a-5c2f1e7d4a10`;
      const result = await (await page.request.get(url)).json();
      expect(result.items.map((b: { id: string }) => b.id)).not.toContain(id);
      more = result.hasNext;
    }
  });

  test('sem sessão, pedir uma página responde 401', async ({ request }) => {
    expect((await request.get('/v1/bookings?page=2')).status()).toBe(401);
  });

  test('sessão encerrada ao trocar de página: o painel pede o login e esconde a lista', async ({ page, context }, info) => {
    await signIn(page, 'ana');
    await twoPages(page);
    await page.goto('/painel/orcamentos');
    await expect(page.locator('main ul li')).toHaveCount(20);
    await context.clearCookies();
    await page.unroute('**/v1/studio/orders?page=*');

    await page.getByRole('button', { name: 'Próxima' }).click();

    await expect(page.getByRole('link', { name: 'Entrar' })).toBeVisible();
    await expect(page.locator('main ul li')).toHaveCount(0);
    await info.attach('sessão encerrada', { body: await page.screenshot(), contentType: 'image/png' });
  });
});

test.describe('Paginação: casos de borda', () => {
  test('número de página estranho não quebra a API', async ({ page }) => {
    await signIn(page, 'ana');
    const get = (value: string) => page.request.get(`/v1/bookings?page=${value}`);

    for (const value of ['0', '-5']) expect((await (await get(value)).json()).page).toBe(1);
    for (const value of ['abc', '1.5', '99999999999']) expect((await get(value)).status()).toBe(400);
    const beyond = await (await get('2000000000')).json();
    expect(beyond).toMatchObject({ items: [], hasNext: false });
  });
});

test.describe('Paginação: falhas', () => {
  test('com o Booking fora do ar, a página atual continua na tela e dá para tentar de novo', async ({ page, stack }, info) => {
    await signIn(page, 'ana');
    await twoPages(page);
    await page.goto('/painel/orcamentos');
    const rows = page.locator('main ul li');
    await expect(rows).toHaveCount(20);
    await page.unroute('**/v1/studio/orders?page=*');

    await stack.stop('Booking');
    try {
      await page.getByRole('button', { name: 'Próxima' }).click();
      await expect(page.getByRole('alert')).toContainText('Não foi possível carregar');
      await expect(page.getByText('Página 1')).toBeVisible();
      await expect(rows).toHaveCount(20);
      await info.attach('falha ao trocar de página', { body: await page.screenshot(), contentType: 'image/png' });
    } finally {
      await stack.start('Booking');
    }

    await twoPages(page);
    await page.getByRole('button', { name: 'Próxima' }).click();
    await expect(page.getByText('Página 2')).toBeVisible();
    await expect(page.getByRole('alert')).toHaveCount(0);
  });
});
