import { execFileSync } from 'node:child_process';
import { randomUUID } from 'node:crypto';
import type { APIResponse, Browser, BrowserContextOptions, Page } from '@playwright/test';
import { login } from './api.ts';
import { fillSignup, linkSentTo, newEmail } from './cadastro.ts';
import { expect, root } from './stack.ts';

// Do pedido ao horário marcado, pela API do gateway, para os testes que começam no meio do caminho.
export const anaTenant = '0f8b6c1e-3a52-4d7e-9b0a-5c2f1e7d4a10';
export const csrf = { 'X-CSRF': '1' };
export const pdf = Buffer.from('%PDF-1.7 comprovante de teste');

export interface Person {
  page: Page;
  email: string;
}

const gateway: BrowserContextOptions = { baseURL: 'http://localhost:5253' };

/** Uma conta nova de cliente, criada pelas telas do Keycloak, já com a sessão aberta. */
export async function newClient(browser: Browser): Promise<Person> {
  const page = await (await browser.newContext(gateway)).newPage();
  const email = newEmail();
  await page.goto('/bff/register?returnUrl=/bff/user');
  await fillSignup(page, email, 'Caio');
  await page.getByRole('heading', { name: 'Confirme seu e-mail' }).waitFor();
  await page.goto(await linkSentTo(page.request, email));
  await page.waitForURL('**/bff/user');
  return { page, email };
}

export async function tattooer(browser: Browser, user: 'ana' | 'bruno' = 'ana'): Promise<Page> {
  const page = await (await browser.newContext(gateway)).newPage();
  await login(page, user);
  return page;
}

export function createOrder(
  client: Person,
  headers: Record<string, string> = {},
  fields: Record<string, unknown> = {},
): Promise<APIResponse> {
  const data = {
    clientName: 'Caio Cliente',
    idea: `Serpente ${randomUUID().slice(0, 8)}`,
    bodyPart: 'braco',
    widthCm: 10,
    heightCm: 15,
    color: false,
    shading: false,
    phone: '(19) 99999-0000',
    birthDate: '1995-04-12',
    ...fields,
  };
  return client.page.request.post('/v1/orders/ana', {
    headers: { ...csrf, ...headers },
    multipart: { data: JSON.stringify(data) },
  });
}

/** Um pedido à `ana`, já aprovado, com uma sessão de uma hora. */
export async function approvedOrder(client: Person, studio: Page): Promise<string> {
  const created = await createOrder(client);
  expect(created.status()).toBe(201);
  const order = await created.json();
  const approved = await studio.request.post(`/v1/studio/orders/${order.id}/approve`, {
    headers: csrf,
    data: { price: order.minPrice, minutes: 60 },
  });
  expect(approved.status()).toBe(200);
  return order.id;
}

export async function freeSlots(client: Person, orderId: string): Promise<string[]> {
  const response = await client.page.request.get(`/v1/orders/${orderId}/availability`);
  expect(response.status()).toBe(200);
  const { days }: { days: { starts: string[] }[] } = await response.json();
  return days.flatMap((day) => day.starts);
}

const file = (buffer: Buffer) => ({ name: 'comprovante.pdf', mimeType: 'application/pdf', buffer });

export function book(
  client: Person,
  orderId: string,
  startsAt: string,
  buffer = pdf,
  headers: Record<string, string> = {},
) {
  return client.page.request.post(`/v1/orders/${orderId}/booking`, {
    headers: { ...csrf, ...headers },
    multipart: { startsAt, file: file(buffer) },
  });
}

export const resubmit = (client: Person, orderId: string, buffer = pdf) =>
  client.page.request.post(`/v1/orders/${orderId}/proof`, { headers: csrf, multipart: { file: file(buffer) } });

/** Marca o primeiro horário livre e devolve a reserva. */
export async function reserve(client: Person, studio: Page) {
  const orderId = await approvedOrder(client, studio);
  const [startsAt] = await freeSlots(client, orderId);
  const response = await book(client, orderId, startsAt);
  expect(response.status()).toBe(200);
  return { orderId, startsAt, bookingId: (await response.json()).booking.id as string };
}

export const review = (studio: Page, bookingId: string, action: 'approve' | 'reject', data?: object) =>
  studio.request.post(`/v1/bookings/${bookingId}/${action}`, { headers: csrf, data });

export async function statusOf(client: Person, orderId: string): Promise<string> {
  return (await (await client.page.request.get(`/v1/orders/${orderId}`)).json()).status;
}

/** Direto no banco, para o que a tela não faz. Só com valores gerados pelo próprio teste. */
export function sql(command: string) {
  execFileSync(
    'docker',
    ['compose', 'exec', '-T', 'postgres', 'psql', '-U', 'nankora', '-d', 'nankora_booking', '-v', 'ON_ERROR_STOP=1', '-c', command],
    { cwd: root, stdio: 'ignore' },
  );
}

let block = Number(process.env.TEST_WORKER_INDEX ?? 0) * 100_000 + Math.floor(Math.random() * 100_000);

/** Reservas confirmadas e sem pedido, anos à frente, para as telas de lista. Um `from` maior fica mais longe. */
export function seedBookings(names: string[], from = 3_000) {
  const rows = names.map((name) => {
    const day = (block += 1) * 2 + from;
    const start = `now() + interval '${day} days'`;
    const end = `now() + interval '${day} days 1 hour'`;
    const quoted = name.replaceAll("'", "''");
    const id = randomUUID();
    return { id, values: `('${id}', '${anaTenant}', '${quoted}', 'lista@nankora.test', ${start}, ${end}, ${end}, 'Confirmada', now(), now())` };
  });
  sql(
    'INSERT INTO bookings (id, tenant_id, client_name, client_email, starts_at, ends_at, blocked_until, status, proof_deadline, created_at) VALUES ' +
      rows.map((row) => row.values).join(', '),
  );
  return rows.map((row) => row.id);
}
