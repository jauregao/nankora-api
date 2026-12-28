import type { Page } from '@playwright/test';
import { login, post } from '../support/api.ts';
import { expect, test } from '../support/stack.ts';

const quotes = '/v1/public/ana/quotes';
const piece = { widthCm: 10, heightCm: 15, bodyPart: 'braco', color: false, shading: false };
const csrf = { 'X-CSRF': '1' };

// A mesma tabela semeada para a Ana. Cada teste que mexe nela a devolve assim.
const anaTable = {
  pricePerCm2: 4,
  minimumPrice: 200,
  colorMultiplier: 1.3,
  shadingMultiplier: 1.2,
  cm2PerHour: 60,
  rangePercent: 15,
  bodyPartMultipliers: { antebraco: 1, braco: 1, perna: 1, costas: 1.1, costela: 1.4 },
};

async function savePrices(page: Page, table: object) {
  const response = await page.request.put('/v1/studio/price-table', { data: table, headers: csrf });
  expect(response.status()).toBe(200);
}

test.describe('Orçamento: caminho feliz', () => {
  test.beforeAll(async ({ stack }) => stack.restart('Gateway'));

  test('o cliente vê a página pública e recebe a faixa de preço sem fazer login', async ({ request }, info) => {
    const studio = await (await request.get('/v1/public/ana')).json();
    expect(studio.displayName).toBe('Ana Tattoo');
    expect(studio.bodyParts).toContain('braco');

    const quote = await post(request, info, quotes, piece);

    expect(quote.status).toBe(200);
    expect(quote.body).toEqual({ minPrice: 510, maxPrice: 690, estimatedMinutes: 150 }); // 150 cm² × R$ 4
  });

  test('o tatuador muda o preço e o próximo orçamento já usa o novo', async ({ page, request }, info) => {
    await login(page, 'ana');
    try {
      await savePrices(page, { ...anaTable, pricePerCm2: 8 });

      const quote = await post(request, info, quotes, piece);

      expect(quote.body).toEqual({ minPrice: 1020, maxPrice: 1380, estimatedMinutes: 150 });
    } finally {
      await savePrices(page, anaTable);
    }
  });
});

test.describe('Orçamento: segurança', () => {
  test.beforeAll(async ({ stack }) => stack.restart('Gateway'));

  test('sem sessão ninguém lê nem altera preços e perfil', async ({ request }) => {
    for (const path of ['/v1/studio/price-table', '/v1/studio/profile']) {
      expect((await request.get(path)).status()).toBe(401);
      expect((await request.put(path, { data: {}, headers: csrf })).status()).toBe(401);
    }
  });

  test('alterar preços com sessão aberta exige o cabeçalho X-CSRF', async ({ page }) => {
    await login(page, 'ana');

    const response = await page.request.put('/v1/studio/price-table', { data: { ...anaTable, pricePerCm2: 1 } });

    expect(response.status()).toBe(403);
    expect((await (await page.request.get('/v1/studio/price-table')).json()).pricePerCm2).toBe(4);
  });

  test('um tatuador grava só a própria tabela, e a do outro não muda', async ({ page }) => {
    await login(page, 'bruno');
    await savePrices(page, { ...anaTable, pricePerCm2: 99, tenantId: '0f8b6c1e-3a52-4d7e-9b0a-5c2f1e7d4a10' });

    const ana = await page.request.post(quotes, { data: piece, headers: csrf });
    expect((await ana.json()).maxPrice).toBe(690);
    const bruno = await page.request.get('/v1/studio/price-table');
    expect((await bruno.json()).pricePerCm2).toBe(99);
  });

  test('a página pública não mostra e-mail nem a tabela de preços', async ({ request }) => {
    const body = await (await request.get('/v1/public/ana')).text();

    expect(body).not.toContain('@');
    expect(body).not.toContain('pricePerCm2');
  });
});

test.describe('Orçamento: casos de borda', () => {
  test.beforeEach(async ({ stack }) => stack.restart('Gateway'));

  const invalid: [string, object, string][] = [
    ['largura zero', { widthCm: 0 }, 'widthCm'],
    ['altura acima de 100 cm', { heightCm: 100.1 }, 'heightCm'],
    ['parte do corpo desconhecida', { bodyPart: 'orelha' }, 'bodyPart'],
    ['parte do corpo que o tatuador não atende', { bodyPart: 'pescoco' }, 'bodyPart'],
    ['sem parte do corpo', { bodyPart: null }, 'bodyPart'],
  ];

  for (const [name, override, field] of invalid) {
    test(`recusa ${name}`, async ({ request }, info) => {
      const response = await post(request, info, quotes, { ...piece, ...override });

      expect(response.status).toBe(400);
      expect(Object.keys(response.body.errors)).toContain(field);
    });
  }

  test('número grande demais recebe 400, não erro do servidor', async ({ request }) => {
    const response = await request.post(quotes, {
      data: Buffer.from('{"widthCm":1e999,"heightCm":10,"bodyPart":"braco"}'),
      headers: { 'Content-Type': 'application/json' },
    });

    expect(response.status()).toBe(400);
  });

  test('tatuador inexistente recebe 404', async ({ request }) => {
    expect((await request.get('/v1/public/ninguem')).status()).toBe(404);
    expect((await request.post('/v1/public/ninguem/quotes', { data: piece })).status()).toBe(404);
  });

  test.fixme('o preço cabe em uma tabela: ainda sem exemplos de tatuadores de verdade (ADR 0013)', async () => {});
  test.fixme('tela de orçamento no front: esta entrega é só a API', async () => {});
});

test.describe('Orçamento: falhas', () => {
  test.beforeAll(async ({ stack }) => stack.restart('Gateway'));

  test('com Kafka parado o orçamento continua respondendo', async ({ request, stack }, info) => {
    stack.compose('stop', 'kafka');
    try {
      expect((await post(request, info, quotes, piece)).status).toBe(200);
    } finally {
      stack.compose('start', 'kafka');
    }
  });

  test('com o Keycloak parado a página pública e o orçamento continuam', async ({ request, stack }, info) => {
    stack.compose('stop', 'keycloak');
    try {
      expect((await request.get('/v1/public/ana')).status()).toBe(200);
      expect((await post(request, info, quotes, piece)).status).toBe(200);
    } finally {
      stack.compose('start', 'keycloak');
      await expect
        .poll(() => request.get('http://localhost:8080/realms/nankora').then((r) => r.status(), () => 0), { timeout: 90_000 })
        .toBe(200);
    }
  });
});
