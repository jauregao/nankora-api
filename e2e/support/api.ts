import { randomUUID } from 'node:crypto';
import type { APIRequestContext, Page, TestInfo } from '@playwright/test';
import { env, expect } from './stack.ts';

export const mailpit = 'http://localhost:8025';

export const uniqueEmail = () => `cliente-${randomUUID().slice(0, 8)}@nankora.test`;

// A agenda não aceita sobreposição: cada pedido ganha o próprio dia. O índice do worker separa os blocos
// quando o Playwright reinicia o processo depois de uma falha.
let slot = Number(process.env.TEST_WORKER_INDEX ?? 0) * 500;
export const nextSlot = () => ++slot;

export function payload(overrides: Record<string, unknown> = {}, daysAhead = 9, hours = 3) {
  const start = new Date(Date.now() + (daysAhead + 137 * nextSlot()) * 86_400_000);
  start.setUTCHours(17, 0, 0, 0); // 14:00 em São Paulo
  return {
    clientName: 'Cliente Teste',
    clientEmail: uniqueEmail(),
    startsAt: start.toISOString(),
    endsAt: new Date(start.getTime() + hours * 3_600_000).toISOString(),
    ...overrides,
  };
}

/** Faz a chamada e anexa pedido e resposta ao relatório, como evidência. */
export async function post(
  request: APIRequestContext,
  info: TestInfo,
  url: string,
  data: unknown,
  headers: Record<string, string> = {},
) {
  const response = await request.post(url, { data: data as object, headers });
  const body = await response.text();
  await info.attach(`POST ${url} → ${response.status()}`, {
    contentType: 'application/json',
    body: JSON.stringify({ request: data, status: response.status(), response: tryJson(body) }, null, 2),
  });
  return { status: response.status(), body: tryJson(body) as any };
}

function tryJson(text: string): unknown {
  try {
    return JSON.parse(text);
  } catch {
    return text;
  }
}

export async function emailsTo(request: APIRequestContext, address: string) {
  const response = await request.get(`${mailpit}/api/v1/search`, { params: { query: `to:${address}` } });
  return (await response.json()).messages as { ID: string; Subject: string }[];
}

export async function waitForEmail(request: APIRequestContext, address: string, timeout = 90_000) {
  // Um Mailpit que acabou de voltar recusa conexões por um instante: erro aqui conta como "ainda não chegou".
  await expect
    .poll(() => emailsTo(request, address).then((messages) => messages.length, () => 0), { timeout })
    .toBeGreaterThan(0);
  return (await emailsTo(request, address))[0];
}

/** Login de verdade, pela tela do Keycloak. */
export async function login(page: Page, user: 'ana' | 'bruno') {
  await page.goto('/bff/login');
  await page.locator('#username').fill(user);
  await page.locator('#password').fill(env.DEV_USER_PASSWORD);
  await page.locator('#kc-login').click();
  await page.waitForURL('**/bff/user');
}
