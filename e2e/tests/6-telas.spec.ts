import type { APIRequestContext, Page } from '@playwright/test';
import { emailsTo, mailpit, nextSlot, payload, uniqueEmail, waitForEmail } from '../support/api.ts';
import { env, expect, test } from '../support/stack.ts';

// Pelas telas do nankora-web, servidas pelo Angular com o proxy para o gateway.
test.use({ baseURL: 'http://localhost:4200', timezoneId: 'America/Sao_Paulo', locale: 'pt-BR' });

/** A página de cada tatuador mora no próprio subdomínio. */
const ana = 'http://ana.localhost:4200';

const submit = (page: Page) => page.getByRole('button', { name: 'Reservar' }).click();

async function fill(page: Page, fields: { name?: string; email?: string; start?: string; hours?: string }) {
  await page.getByLabel('Nome').fill(fields.name ?? 'Cliente Tela');
  await page.getByLabel('E-mail').fill(fields.email ?? uniqueEmail());
  await page.getByLabel('Início').fill(fields.start ?? new Date(Date.UTC(2100, 0, nextSlot(), 14)).toISOString().slice(0, 16));
  if (fields.hours !== undefined) await page.getByLabel('Duração em horas').fill(fields.hours);
}

async function signIn(page: Page, user: 'ana' | 'bruno') {
  await page.goto('/painel');
  await page.getByRole('link', { name: 'Entrar' }).click();
  await page.locator('#username').fill(user);
  await page.locator('#password').fill(env.DEV_USER_PASSWORD);
  await page.locator('#kc-login').click();
  await page.waitForURL('http://localhost:4200/painel');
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
  test('cliente reserva pelo formulário, recebe o e-mail e a tatuadora vê no painel', async ({ page, request }, info) => {
    const errors = javascriptErrors(page);
    const email = uniqueEmail();
    const name = `Maria Antônia ${email.slice(8, 16)}`;

    await page.goto(ana);
    await expect(page.getByRole('heading', { name: 'Reservar com ana' })).toBeVisible();
    await fill(page, { name, email, start: '2099-05-10T14:00', hours: '3' });
    await submit(page);
    await expect(page.getByRole('status')).toContainText('Pedido registrado');
    await expect(page.getByLabel('Nome')).toHaveValue('');
    await info.attach('reserva enviada', { body: await page.screenshot(), contentType: 'image/png' });

    const message = await waitForEmail(request, email);
    await page.goto(`${mailpit}/view/${message.ID}`);
    await expect(page.getByText(/10\/05\/2099 às 14:00/).first()).toBeVisible();

    await signIn(page, 'ana');
    const row = page.getByRole('row').filter({ hasText: name });
    await expect(row).toContainText('10/05/2099 14:00');
    await expect(row).toContainText('10/05/2099 17:00');
    await info.attach('painel da ana', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });

    await page.getByRole('link', { name: 'Sair' }).click();
    await page.waitForURL('http://localhost:4200/');
    await page.goto('/painel');
    await expect(page.getByRole('link', { name: 'Entrar' })).toBeVisible();
    expect(errors).toEqual([]);
  });
});

test.describe('Telas: segurança', () => {
  test('um tatuador não vê no painel a reserva de outro', async ({ page }, info) => {
    const name = `Só da Ana ${uniqueEmail().slice(8, 16)}`;
    await page.goto(ana);
    await fill(page, { name });
    await submit(page);
    await expect(page.getByRole('status')).toBeVisible();

    await signIn(page, 'bruno');
    await expect(page.getByRole('table')).toBeVisible();
    await expect(page.getByRole('cell', { name })).toHaveCount(0);
    await info.attach('painel do bruno', { body: await page.screenshot(), contentType: 'image/png' });
  });

  test('sem sessão, o painel só oferece o login e não mostra reservas', async ({ page }) => {
    await page.goto('/painel');

    await expect(page.getByRole('link', { name: 'Entrar' })).toBeVisible();
    await expect(page.getByRole('table')).toHaveCount(0);
  });

  test('nome com HTML aparece como texto no painel e não é executado', async ({ page }, info) => {
    let dialogs = 0;
    page.on('dialog', (dialog) => { dialogs++; void dialog.dismiss(); });
    const name = `<img src=x onerror=alert(1)> ${uniqueEmail().slice(8, 16)}`;

    await page.goto(ana);
    await fill(page, { name });
    await submit(page);
    await expect(page.getByRole('status')).toBeVisible();
    await signIn(page, 'ana');

    await expect(page.getByRole('cell', { name })).toBeVisible();
    await expect(page.locator('td img')).toHaveCount(0);
    expect(dialogs).toBe(0);
    await info.attach('HTML como texto', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });
  });

  test('o login iniciado pelo front não leva a outro site', async ({ page }) => {
    await page.goto('/bff/login?returnUrl=https://example.com');
    await page.locator('#username').fill('ana');
    await page.locator('#password').fill(env.DEV_USER_PASSWORD);
    await page.locator('#kc-login').click();

    await page.waitForURL('http://localhost:4200/bff/user');
  });
});

test.describe('Telas: casos de borda', () => {
  const invalid: [string, Parameters<typeof fill>[1], RegExp][] = [
    ['nome em branco', { name: '   ' }, /Informe o nome/],
    ['e-mail inválido', { email: 'sem-arroba' }, /e-mail válido/],
    ['sem horário', { start: '' }, /Informe o início/],
    ['horário no passado', { start: '2020-01-01T10:00' }, /no futuro/],
    ['duração zero', { hours: '0' }, /depois do início/],
    ['duração acima de 12 horas', { hours: '13' }, /até 12 horas/],
    ['duração em branco', { hours: '' }, /depois do início/],
    ['duração absurda', { hours: '999999999999' }, /até 12 horas/],
  ];

  for (const [name, fields, message] of invalid) {
    test(`mostra o erro para ${name}`, async ({ page }, info) => {
      const errors = javascriptErrors(page);
      await page.goto(ana);
      await fill(page, fields);
      await submit(page);

      await expect(page.getByRole('alert')).toContainText(message);
      await expect(page.getByRole('status')).toHaveCount(0);
      expect(errors).toEqual([]);
      await info.attach(name, { body: await page.screenshot(), contentType: 'image/png' });
    });
  }

  test('tatuador inexistente mostra "não encontrado"', async ({ page }) => {
    await page.goto('http://ninguem.localhost:4200');

    await expect(page.getByRole('alert')).toContainText('Tatuador não encontrado.');
    await expect(page.getByRole('button', { name: 'Reservar' })).toHaveCount(0);
  });

  test('endereço que não existe leva à página de reserva', async ({ page }) => {
    const errors = javascriptErrors(page);
    await page.goto(`${ana}/nada/aqui`);

    await expect(page.getByRole('heading', { name: 'Reservar com ana' })).toBeVisible();
    expect(errors).toEqual([]);
  });

  test('clique e Enter repetidos enquanto envia criam uma reserva só', async ({ page, request }) => {
    let posts = 0;
    await page.route('**/v1/public/*/bookings', async (route) => {
      posts++;
      await new Promise((resolve) => setTimeout(resolve, 1_500));
      await route.continue();
    });
    const email = uniqueEmail();
    await page.goto(ana);
    await fill(page, { email });

    await page.getByRole('button', { name: 'Reservar' }).dblclick();
    await page.getByLabel('Nome').press('Enter');

    await expect(page.getByRole('status')).toBeVisible();
    await waitForEmail(request, email);
    expect(posts).toBe(1);
    expect(await emailsTo(request, email)).toHaveLength(1);
  });

  test.fixme('o painel mostra os horários no fuso do tatuador, e não no do navegador', async () => {});
  test('o painel pagina as reservas, sem repetir, e a mais à frente aparece primeiro', async ({ page, request }, info) => {
    const errors = javascriptErrors(page);
    const name = `Página um ${uniqueEmail().slice(8, 16)}`;
    const create = (data: object) => request.post('http://localhost:4200/v1/public/ana/bookings', { data });
    for (let i = 0; i < 21; i++) await create(payload());
    expect((await create(payload({ clientName: name }, 40_000))).status()).toBe(201);

    await signIn(page, 'ana');
    const rows = page.locator('tbody tr');
    await expect(rows).toHaveCount(20);
    await expect(rows.first()).toContainText(name);
    await expect(page.getByRole('button', { name: 'Anterior' })).toBeDisabled();
    const firstPage = await rows.allInnerTexts();

    await page.getByRole('button', { name: 'Próxima' }).click();
    await expect(page.getByText('Página 2')).toBeVisible();
    await expect(page.getByRole('cell', { name })).toHaveCount(0);
    await expect(rows.first()).toBeVisible();
    const all = await page.request.get('/v1/bookings?page=1');
    const next = await page.request.get('/v1/bookings?page=2');
    const ids = [...(await all.json()).items, ...(await next.json()).items].map((b: { id: string }) => b.id);
    expect(new Set(ids).size).toBe(ids.length);
    await info.attach('segunda página', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });

    await page.getByRole('button', { name: 'Anterior' }).click();
    await expect(rows).toHaveText(firstPage, { useInnerText: true });
    expect(errors).toEqual([]);
  });
});

test.describe('Telas: falhas', () => {
  test('com o Booking fora do ar, o formulário avisa e mantém o que foi digitado', async ({ page, stack }, info) => {
    await page.goto(ana);
    await fill(page, { name: 'Não perder' });
    await stack.stop('Booking');
    try {
      await submit(page);
      await expect(page.getByRole('alert')).toContainText('Não foi possível reservar');
      await expect(page.getByLabel('Nome')).toHaveValue('Não perder');
      await expect(page.getByRole('button', { name: 'Reservar' })).toBeEnabled();
      await info.attach('booking fora do ar', { body: await page.screenshot(), contentType: 'image/png' });
    } finally {
      await stack.start('Booking');
    }
  });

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

  test('ao passar do limite de requisições, o formulário pede para esperar', async ({ page, request }) => {
    for (let i = 0; i < 30; i++) {
      await request.post('http://localhost:4200/v1/public/nao-existe/bookings', { data: payload() });
    }
    await page.goto(ana);
    await fill(page, {});
    await submit(page);

    await expect(page.getByRole('alert')).toContainText('Muitas tentativas');
  });
});

/** Duas páginas garantidas para a ana. */
async function twoPages(request: APIRequestContext) {
  for (let i = 0; i < 21; i++) await request.post('http://localhost:4200/v1/public/ana/bookings', { data: payload() });
}

test.describe('Paginação: segurança', () => {
  test('o outro tatuador não vê a reserva em nenhuma página, nem pedindo o tenant na URL', async ({ page, request }) => {
    const created = await request.post('http://localhost:4200/v1/public/ana/bookings', { data: payload({}, 40_000) });
    const { id } = await created.json();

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

  test('sessão encerrada ao trocar de página: o painel pede o login e esconde as reservas', async ({ page, context, request }, info) => {
    await twoPages(request);
    await signIn(page, 'ana');
    await expect(page.locator('tbody tr')).toHaveCount(20);
    await context.clearCookies();

    await page.getByRole('button', { name: 'Próxima' }).click();

    await expect(page.getByRole('link', { name: 'Entrar' })).toBeVisible();
    await expect(page.getByRole('table')).toHaveCount(0);
    await expect(page.getByRole('alert')).toHaveCount(0);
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

  test('clique duplo em Próxima avança uma página e pede uma vez só', async ({ page, request }) => {
    await twoPages(request);
    await signIn(page, 'ana');
    await expect(page.locator('tbody tr')).toHaveCount(20);
    let calls = 0;
    await page.route('**/v1/bookings?**', async (route) => {
      calls++;
      await new Promise((resolve) => setTimeout(resolve, 1_000));
      await route.continue();
    });

    await page.getByRole('button', { name: 'Próxima' }).dblclick();

    await expect(page.getByText('Página 2')).toBeVisible();
    expect(calls).toBe(1);
  });
});

test.describe('Paginação: falhas', () => {
  test('com o Booking fora do ar, a página atual continua na tela e dá para tentar de novo', async ({ page, request, stack }, info) => {
    await twoPages(request);
    await signIn(page, 'ana');
    const rows = page.locator('tbody tr');
    await expect(rows).toHaveCount(20);
    const first = await rows.first().innerText();

    await stack.stop('Booking');
    try {
      await page.getByRole('button', { name: 'Próxima' }).click();
      await expect(page.getByRole('alert')).toContainText('Não foi possível carregar');
      await expect(page.getByText('Página 1')).toBeVisible();
      await expect(rows.first()).toHaveText(first, { useInnerText: true });
      await info.attach('falha ao trocar de página', { body: await page.screenshot(), contentType: 'image/png' });
    } finally {
      await stack.start('Booking');
    }

    await page.getByRole('button', { name: 'Próxima' }).click();
    await expect(page.getByText('Página 2')).toBeVisible();
    await expect(page.getByRole('alert')).toHaveCount(0);
  });
});
