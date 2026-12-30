// Estúdio de demonstração: um tatuador e um cliente para cada situação da plataforma. Contas no README.
//
//   node demo/seed.mjs --apagar-tudo
//
// APAGA os dados locais (bancos, contas e e-mails) e recria a demonstração. Só fala com localhost e com os
// containers do Compose. Precisa da infraestrutura e dos quatro serviços no ar. Sem dependências: Node 24.
import { execFileSync } from 'node:child_process';
import { createHmac, randomUUID } from 'node:crypto';
import { readFileSync } from 'node:fs';
import { deflateSync } from 'node:zlib';

const gateway = 'http://localhost:5253';
const keycloak = 'http://localhost:8080';
const mailpit = 'http://localhost:8025';
const password = 'demo-nankora-2026'; // pública de propósito: estas contas só existem na máquina de quem roda
const tattooerEmail = 'tatuadora@nankora.test';
const ana = '0f8b6c1e-3a52-4d7e-9b0a-5c2f1e7d4a10'; // o estúdio que o Booking cria em desenvolvimento
const devUsers = { ana: 'a1000000-0000-4000-8000-000000000001', bruno: 'a1000000-0000-4000-8000-000000000002' };

const env = Object.fromEntries(
  readFileSync(process.env.NANKORA_ENV_FILE ?? new URL('../.env', import.meta.url), 'utf8')
    .split(/\r?\n/)
    .filter((line) => line.includes('=') && !line.startsWith('#'))
    .map((line) => [line.slice(0, line.indexOf('=')), line.slice(line.indexOf('=') + 1)]),
);

if (process.argv.includes('--codigo-admin')) {
  console.log(await adminCode());
  process.exit(0);
}
if (!process.argv.includes('--apagar-tudo')) {
  console.error('Este script APAGA os dados locais antes de criar a demonstração. Para continuar:\n  node demo/seed.mjs --apagar-tudo');
  process.exit(1);
}

/** Código do segundo fator do admin (RFC 6238). Espera o próximo se o atual está no fim. */
async function adminCode() {
  const left = () => 30 - (Math.floor(Date.now() / 1000) % 30);
  if (left() < 15) await sleep(left() * 1000);
  const counter = Buffer.alloc(8);
  counter.writeBigUInt64BE(BigInt(Math.floor(Date.now() / 30_000)));
  const digest = createHmac('sha1', env.ADMIN_DEV_TOTP_SECRET).update(counter).digest();
  const offset = digest.at(-1) & 15;
  return String((digest.readUInt32BE(offset) & 0x7fffffff) % 1_000_000).padStart(6, '0');
}

function sleep(ms) {
  return new Promise((resolve) => setTimeout(resolve, ms));
}

const docker = (...args) => execFileSync('docker', args, { stdio: ['ignore', 'pipe', 'pipe'] }).toString().trim();
const sql = (database, command) =>
  docker('exec', 'nankora-postgres-1', 'psql', '-U', 'nankora', '-d', database, '-v', 'ON_ERROR_STOP=1', '-qAtc', command);
const booking = (command) => sql('nankora_booking', command);

// ---------------------------------------------------------------- limpeza

async function keycloakAdmin() {
  const response = await fetch(`${keycloak}/realms/master/protocol/openid-connect/token`, {
    method: 'POST',
    body: new URLSearchParams({ grant_type: 'password', client_id: 'admin-cli', username: 'admin', password: env.KEYCLOAK_ADMIN_PASSWORD }),
  });
  const { access_token: token, error_description: error } = await response.json();
  if (!token) throw new Error(`Keycloak: ${error}`);
  return async (method, path, body) => {
    const result = await fetch(`${keycloak}/admin/realms/nankora${path}`, {
      method,
      headers: { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' },
      body: body && JSON.stringify(body),
    });
    if (!result.ok) throw new Error(`Keycloak ${method} ${path} → ${result.status} ${await result.text()}`);
    return method === 'GET' ? result.json() : result.headers.get('location');
  };
}

async function reset(admin) {
  for (const tenant of booking('select id from tenants').split(/\s+/).filter(Boolean)) {
    try {
      docker('exec', 'nankora-storage-1', 'sh', '-c', `echo "fs.rm -r /buckets/comprovantes/${tenant}" | weed shell`);
    } catch {
      console.warn('aviso: não consegui apagar os arquivos antigos do armazenamento');
      break;
    }
  }

  const envelopes = ['incoming_envelopes', 'outgoing_envelopes', 'dead_letters', 'dead_letter_history']
    .map((table) => `wolverine.wolverine_${table}`).join(', ');
  // A auditoria do admin fica: ela só acrescenta, de propósito (ADR 0033).
  // session_replication_role: solta o gatilho que guarda o endereço de estúdios excluídos.
  booking(`BEGIN;
    TRUNCATE bookings, agenda_blocks, client_orders, orders, idempotency_keys, erasures, showcase_items,
      studio_fee_charges, studio_fees, studio_onboarding, studio_pages, ${envelopes};
    SET LOCAL session_replication_role = replica;
    DELETE FROM studio_settings WHERE tenant_id <> '${ana}';
    DELETE FROM price_tables WHERE tenant_id <> '${ana}';
    DELETE FROM studio_members WHERE user_id <> '${devUsers.ana}';
    DELETE FROM tenants WHERE id <> '${ana}';
    DELETE FROM pilot_access WHERE email <> 'ana@nankora.test';
    UPDATE tenants SET slug = 'ana', display_name = 'Ana Tattoo', suspended_at = NULL, blocked_at = NULL,
      deleted_at = NULL, chat_enabled = true, email_choices = NULL, agenda_summary_sent_on = NULL WHERE id = '${ana}';
    COMMIT;`);
  sql('nankora_notification', `TRUNCATE sent_emails, ${envelopes}`);
  sql('nankora_assistant', `TRUNCATE chat_usage, conversations, knowledge_chunks, ${envelopes}`);
  if (sql('nankora_assistant', "select to_regclass('public.chat_account_usage') is not null") === 't')
    sql('nankora_assistant', 'TRUNCATE chat_account_usage');

  const keep = new Set(Object.values(devUsers));
  for (const user of await admin('GET', '/users?max=5000'))
    if (!keep.has(user.id) && !user.username.startsWith('service-account-')) await admin('DELETE', `/users/${user.id}`);
  await fetch(`${mailpit}/api/v1/messages`, { method: 'DELETE' });
}

// ---------------------------------------------------------------- sessão pelo gateway

/** Entra pela tela do Keycloak, como o navegador, guardando os cookies de cada origem. */
async function signIn(email) {
  const jar = new Map();
  async function go(url, init = {}) {
    for (let hops = 0; hops < 10; hops++) {
      const origin = new URL(url).origin;
      const cookies = jar.get(origin) ?? new Map();
      jar.set(origin, cookies);
      const response = await fetch(url, {
        ...init, redirect: 'manual',
        headers: { ...init.headers, cookie: [...cookies].map(([k, v]) => `${k}=${v}`).join('; ') },
      });
      for (const line of response.headers.getSetCookie()) {
        const [pair] = line.split(';');
        const at = pair.indexOf('=');
        cookies.set(pair.slice(0, at), pair.slice(at + 1));
      }
      const next = response.headers.get('location');
      if (!next) return { response, url };
      url = new URL(next, url).href;
      init = {};
    }
    throw new Error('redirecionamentos demais no login');
  }
  const form = await go(`${gateway}/bff/login?returnUrl=/bff/user`);
  const action = (await form.response.text()).match(/action="([^"]+)"/)?.[1]?.replaceAll('&amp;', '&');
  if (!action) throw new Error('não achei o formulário de login do Keycloak');
  const done = await go(action, { method: 'POST', body: new URLSearchParams({ username: email, password }) });
  if (!done.response.ok) throw new Error(`login de ${email} falhou (${done.response.status})`);
  const session = jar.get(gateway);

  async function call(method, path, body) {
    for (;;) {
      const json = body !== undefined && !(body instanceof FormData);
      const response = await fetch(gateway + path, {
        method, redirect: 'manual',
        headers: {
          'X-CSRF': '1', cookie: [...session].map(([k, v]) => `${k}=${v}`).join('; '),
          ...(json ? { 'Content-Type': 'application/json' } : {}),
        },
        body: json ? JSON.stringify(body) : body,
      });
      if (response.status === 429) { await sleep(20_000); continue; }
      const text = await response.text();
      if (!response.ok) throw new Error(`${email} ${method} ${path} → ${response.status} ${text.slice(0, 300)}`);
      try { return JSON.parse(text); } catch { return text; }
    }
  }
  return { email, call };
}

async function account(admin, email, firstName) {
  const location = await admin('POST', '/users', {
    username: email, email, firstName, enabled: true, emailVerified: true,
    credentials: [{ type: 'password', value: password, temporary: false }],
  });
  return { ...(await signIn(email)), id: location.split('/').pop() };
}

// ---------------------------------------------------------------- arquivos de mentira

const crcTable = Array.from({ length: 256 }, (_, n) => {
  for (let k = 0; k < 8; k++) n = n & 1 ? 0xedb88320 ^ (n >>> 1) : n >>> 1;
  return n >>> 0;
});
function chunk(type, data) {
  const body = Buffer.concat([Buffer.from(type), data]);
  let crc = 0xffffffff;
  for (const byte of body) crc = crcTable[(crc ^ byte) & 255] ^ (crc >>> 8);
  const out = Buffer.alloc(body.length + 8);
  out.writeUInt32BE(data.length, 0);
  body.copy(out, 4);
  out.writeUInt32BE((crc ^ 0xffffffff) >>> 0, body.length + 4);
  return out;
}

/** Um desenho geométrico, diferente a cada `seed`: fundo claro, anéis e traços. */
function picture(seed) {
  const size = 480;
  const rows = Buffer.alloc((size * 3 + 1) * size);
  const tint = [(seed * 53) % 90, (seed * 97) % 90, (seed * 31) % 90];
  for (let y = 0; y < size; y++)
    for (let x = 0; x < size; x++) {
      const dx = x - size / 2, dy = y - size / 2;
      const r = Math.hypot(dx, dy);
      const wave = 130 + 40 * Math.sin(Math.atan2(dy, dx) * (3 + (seed % 5)));
      const ink = Math.abs(r - wave) < 6 || Math.abs(r - 190) < 3 || (r < wave && Math.abs((x + y * (seed % 3)) % 60) < 4);
      const at = y * (size * 3 + 1) + 1 + x * 3;
      for (let c = 0; c < 3; c++) rows[at + c] = ink ? tint[c] : 232 - tint[c] / 3;
    }
  const header = Buffer.alloc(13);
  header.writeUInt32BE(size, 0);
  header.writeUInt32BE(size, 4);
  header.set([8, 2, 0, 0, 0], 8);
  return new Blob([Buffer.concat([Buffer.from([137, 80, 78, 71, 13, 10, 26, 10]), chunk('IHDR', header),
    chunk('IDAT', deflateSync(rows)), chunk('IEND', Buffer.alloc(0))])], { type: 'image/png' });
}

const proof = () => new Blob(['%PDF-1.7 comprovante de demonstracao'], { type: 'application/pdf' });

function multipart(fields) {
  const form = new FormData();
  for (const [name, value] of Object.entries(fields))
    if (value instanceof Blob) form.append(name, value, value.type === 'application/pdf' ? 'comprovante.pdf' : 'imagem.png');
    else form.append(name, String(value));
  return form;
}

// ---------------------------------------------------------------- o estúdio

const settings = {
  displayName: 'Ana Tattoo', ownerName: 'Ana Souza', city: 'Campinas', whatsApp: '(19) 99999-0000', instagram: 'anatattoo.demo',
  bio: 'Estúdio de demonstração: fineline, old school e pontilhismo.', minimumAge: 18,
  deposit: { pixKeyType: 'email', pixKey: 'pix@nankora.test', pixName: 'Ana Souza', type: 'percent', value: 30, deadlineHours: 48 },
  schedule: {
    days: [0, 1, 2, 3, 4, 5, 6].map((day) => ({ day, from: '09:00', to: '20:00' })),
    lunchFrom: '12:00', lunchTo: '13:00', breakMinutes: 30, noticeDays: 1, replyDays: 5,
  },
  care: { before: null, after: null, warnings: null },
  policies: {
    reschedule: 'Dá para remarcar sozinho até 48 horas antes.', cancel: 'O sinal não volta em cancelamento com menos de 48 horas.',
    noShow: 'Falta sem aviso perde o sinal.', faq: [],
  },
};

async function setUpStudio(studio) {
  for (const section of ['profile', 'deposit', 'schedule', 'rules'])
    await studio.call('PUT', `/v1/studio/settings/${section}`, settings);
  await studio.call('PUT', '/v1/studio/price-table', {
    pricePerCm2: 4, minimumPrice: 200, colorMultiplier: 1.3, shadingMultiplier: 1.2, cm2PerHour: 60, rangePercent: 15,
    bodyPartMultipliers: { antebraco: 1, braco: 1, perna: 1, coxa: 1, costas: 1.1, peito: 1.1, costela: 1.4, pescoco: 1.3, mao: 1.4, pe: 1.3 },
  });
  await studio.call('PUT', '/v1/studio/preferences', {
    chatEnabled: true, emails: { newOrder: true, proofSubmitted: true, proofReminder: true, changes: true, agendaSummary: true },
  });
  const sections = ['capa', 'sobre', 'flashes', 'galeria', 'perguntas', 'politicas', 'contato'].map((id) => ({ id, visible: true }));
  await studio.call('PUT', '/v1/studio/page', { sections, cover: 'dividida', font: 'gotica', colors: { background: '#0f0d0c', text: '#ece5d5', accent: '#e10600' } });
  await studio.call('POST', '/v1/studio/page/publish');
  const flashes = [['Adaga e rosa', 420, 12, 'Disponivel'], ['Mariposa', 350, 10, 'Disponivel'], ['Andorinha', 280, 8, 'Reservado'], ['Serpente', 600, 18, 'Vendido']];
  for (const [n, [name, price, sizeCm, status]] of flashes.entries())
    await studio.call('POST', '/v1/studio/showcase', multipart({ kind: 'flash', photo: picture(n + 1), name, price, sizeCm, status }));
  for (let n = 0; n < 3; n++)
    await studio.call('POST', '/v1/studio/showcase', multipart({ kind: 'gallery', authorized: 'true', photo: picture(n + 7) }));
  await studio.call('PUT', '/v1/studio/fee', {
    enabled: true, place: 'Estúdio Maré', model: 'percent', value: 30, cycle: 'week', dueDay: 5, reminder: true, reminderDays: 2,
  });
  // A taxa passa a valer desde dois meses atrás, para haver cobranças fechadas.
  booking(`UPDATE studio_fees SET charge_from = charge_from - 56`);
}

// ---------------------------------------------------------------- clientes e pedidos

let drawing = 20;
const bookedDays = new Set();

async function order(client, clientName, [idea, bodyPart, widthCm, heightCm, color = false, shading = false], photo = false) {
  const data = { clientName, idea, bodyPart, widthCm, heightCm, color, shading, phone: '(19) 98888-1234', birthDate: '1995-04-12' };
  const fields = { data: JSON.stringify(data) };
  if (photo) fields.photos = picture(drawing++);
  return client.call('POST', '/v1/orders/ana', multipart(fields));
}

const approve = (studio, placed, sessions = 1) =>
  studio.call('POST', `/v1/studio/orders/${placed.id}/approve`, {
    price: Math.round((placed.minPrice + placed.maxPrice) / 2),
    minutes: Math.min(180, Math.max(60, Math.ceil(placed.estimatedMinutes / sessions / 30) * 30)),
    message: 'Aprovado! Pode escolher o horário.', sessions,
  });

/** Marca num dia livre e manda o comprovante. Devolve o id da reserva. */
async function book(client, placed) {
  const { days } = await client.call('GET', `/v1/orders/${placed.id}/availability`);
  const day = days.find((d, n) => n >= 2 && d.starts.length && !bookedDays.has(d.date));
  bookedDays.add(day.date);
  const startsAt = day.starts[Math.floor(day.starts.length / 2)];
  const booked = await client.call('POST', `/v1/orders/${placed.id}/booking`, multipart({ startsAt, file: proof() }));
  return booked.booking.id;
}

async function confirmed(studio, client, placed) {
  const id = await book(client, placed);
  await studio.call('POST', `/v1/bookings/${id}/approve`);
  return id;
}

/** Leva a sessão para `days` dias a partir de hoje (negativo é passado), na hora cheia dada. */
function moveTo(bookingId, days, hour) {
  const start = `(((now() AT TIME ZONE 'America/Sao_Paulo')::date + (${days}) + make_time(${hour}, 0, 0)) AT TIME ZONE 'America/Sao_Paulo')`;
  booking(`UPDATE bookings SET starts_at = ${start}, ends_at = ${start} + (ends_at - starts_at),
    blocked_until = ${start} + (blocked_until - starts_at), created_at = LEAST(created_at, ${start} - interval '7 days')
    WHERE id = '${bookingId}';
    UPDATE orders SET created_at = LEAST(created_at, ${start} - interval '10 days') WHERE id = (SELECT order_id FROM bookings WHERE id = '${bookingId}')`);
}

async function past(studio, client, placed, days, ending = 'complete') {
  const id = await confirmed(studio, client, placed);
  moveTo(id, -days, 14);
  await studio.call('POST', `/v1/studio/sessions/${id}/${ending}`);
}

async function studioSlot(studio, minutes, from) {
  for (let ahead = from; ahead < from + 30; ahead++) {
    const date = new Date(Date.now() + ahead * 864e5).toISOString().slice(0, 10);
    if (bookedDays.has(date)) continue;
    const found = await studio.call('GET', `/v1/studio/slots?date=${date}&minutes=${minutes}`);
    const starts = Array.isArray(found) ? found : (found.starts ?? found.slots);
    if (starts?.length) { bookedDays.add(date); return starts[0]; }
  }
  throw new Error('sem horário livre');
}

/** Pedido aprovado pelo estúdio, pronto para os passos seguintes. */
async function approved(studio, client, name, what, photo, sessions) {
  const placed = await order(client, name, what, photo);
  await approve(studio, placed, sessions);
  return placed;
}

// Cada cliente mostra uma ou mais situações. A mesma lista está nos READMEs da API e do web.
const scenarios = [
  ['julia', 'Júlia', async (studio, me, name) => {
    await past(studio, me, await approved(studio, me, name, ['Ramo de oliveira', 'antebraco', 6, 15], true), 24);
    await confirmed(studio, me, await approved(studio, me, name, ['Lua minguante', 'braco', 5, 8]));
    await approved(studio, me, name, ['Peônia colorida', 'coxa', 12, 14, true, true], true);
    const asked = await order(me, name, ['Frase manuscrita', 'costela', 12, 4]);
    await studio.call('POST', `/v1/studio/orders/${asked.id}/ask`, { text: 'Pode mandar uma foto da letra que você quer?' });
  }],
  ['marcos', 'Marcos', async (studio, me, name) => {
    await order(me, name, ['Constelação de escorpião', 'pescoco', 4, 6], true);
  }],
  ['paula', 'Paula', async (studio, me, name) => {
    // Sem resposta há 4 dias: aparece como urgente no Início.
    const urgent = await order(me, name, ['Borboleta no ombro', 'braco', 8, 8, true]);
    booking(`UPDATE orders SET created_at = now() - interval '110 hours', updated_at = now() - interval '110 hours' WHERE id = '${urgent.id}'`);
  }],
  ['carla', 'Carla', async (studio, me, name) => {
    const answered = await order(me, name, ['Olho geométrico', 'costas', 14, 14], true);
    await studio.call('POST', `/v1/studio/orders/${answered.id}/ask`, { text: 'Tem cicatriz ou outra tatuagem no lugar?' });
    await me.call('POST', `/v1/orders/${answered.id}/reply`, multipart({ text: 'Não, a pele está limpa.', photos: picture(drawing++) }));
  }],
  ['diego', 'Diego', async (studio, me, name) => {
    await approved(studio, me, name, ['Serpente fineline', 'braco', 8, 20], true);
  }],
  ['rafael', 'Rafael', async (studio, me, name) => {
    await book(me, await approved(studio, me, name, ['Peixe koi', 'perna', 15, 20, true, true], true));
  }],
  ['tiago', 'Tiago', async (studio, me, name) => {
    const id = await book(me, await approved(studio, me, name, ['Adaga tradicional', 'antebraco', 7, 16, true]));
    await studio.call('POST', `/v1/bookings/${id}/reject`, { text: 'O comprovante está cortado: não dá para ler o valor.' });
  }],
  ['bianca', 'Bianca', async (studio, me, name) => {
    const project = await approved(studio, me, name, ['Fechamento de costas', 'costas', 30, 40, true, true], true, 3);
    await past(studio, me, project, 17);
    await studio.call('POST', `/v1/studio/orders/${project.id}/sessions`, { startsAt: await studioSlot(studio, 180, 20) });
  }],
  ['helena', 'Helena', async (studio, me, name) => {
    const id = await confirmed(studio, me, await approved(studio, me, name, ['Mandala', 'perna', 12, 12]));
    await studio.call('POST', `/v1/studio/sessions/${id}/reschedule`, { startsAt: await studioSlot(studio, 180, 12) });
  }],
  ['andre', 'André', async (studio, me, name) => {
    const placed = await approved(studio, me, name, ['Navio antigo', 'coxa', 18, 20, true, true]);
    const sessionId = await confirmed(studio, me, placed);
    await me.call('POST', `/v1/orders/${placed.id}/cancel`, { sessionId });
  }],
  ['otavio', 'Otávio', async (studio, me, name) => {
    const id = await confirmed(studio, me, await approved(studio, me, name, ['Montanhas pontilhadas', 'coxa', 14, 10]));
    await studio.call('POST', `/v1/studio/sessions/${id}/cancel`, { reason: 'O estúdio vai fechar para reforma nesse dia.' });
  }],
  ['priscila', 'Priscila', async (studio, me, name) => {
    const placed = await order(me, name, ['Rosa na mão', 'mao', 6, 6, true, true]);
    await studio.call('POST', `/v1/studio/orders/${placed.id}/reject`, { text: 'Não faço cor na mão: o resultado não dura.' });
  }],
  ['nina', 'Nina', async (studio, me, name) => {
    const placed = await approved(studio, me, name, ['Símbolo no pé', 'pe', 4, 4]);
    await me.call('POST', `/v1/orders/${placed.id}/decline`, { text: 'Vou deixar para depois das férias.' });
  }],
  ['lucas', 'Lucas', async (studio, me, name) => {
    await past(studio, me, await approved(studio, me, name, ['Andorinhas', 'peito', 14, 8, true], true), 10);
    await past(studio, me, await approved(studio, me, name, ['Âncora', 'antebraco', 7, 9]), 38);
    await past(studio, me, await approved(studio, me, name, ['Farol', 'braco', 10, 16, false, true]), 45);
    await past(studio, me, await approved(studio, me, name, ['Bússola', 'braco', 9, 9]), 3);
  }],
  ['sofia', 'Sofia', async (studio, me, name) => {
    await past(studio, me, await approved(studio, me, name, ['Libélula', 'antebraco', 7, 7]), 31, 'no-show');
  }],
  ['hoje', 'Bruna', async (studio, me, name) => {
    // Confirmada para hoje às 9h: depois dessa hora dá para concluir ou marcar "não veio".
    const id = await confirmed(studio, me, await approved(studio, me, name, ['Sol e lua', 'braco', 9, 9], true));
    moveTo(id, 0, 9);
  }],
  ['vencido', 'Vera', async (studio, me, name) => {
    const placed = await approved(studio, me, name, ['Coruja', 'braco', 10, 12]);
    booking(`UPDATE orders SET created_at = now() - interval '40 days', updated_at = now() - interval '30 days' WHERE id = '${placed.id}'`);
  }],
  ['expirado', 'Enzo', async (studio, me, name) => {
    const placed = await order(me, name, ['Lobo', 'coxa', 12, 15]);
    booking(`UPDATE orders SET created_at = now() - interval '12 days', updated_at = now() - interval '12 days' WHERE id = '${placed.id}'`);
  }],
];

// ---------------------------------------------------------------- execução

const admin = await keycloakAdmin();
console.log('apagando os dados locais…');
await reset(admin);

console.log('estúdio…');
const studio = await account(admin, tattooerEmail, 'Ana');
booking(`INSERT INTO studio_members (user_id, tenant_id) VALUES ('${studio.id}', '${ana}')`);
// A sessão é a mesma; o vínculo com o estúdio é lido do banco a cada chamada.
await setUpStudio(studio);

const clients = {};
for (const [login, name, run] of scenarios) {
  console.log('cliente', login);
  clients[login] = await account(admin, `${login}@nankora.test`, name);
  await run(studio, clients[login], `${name} (demo)`);
}

console.log('agenda, taxa e piloto…');
const inDays = (n) => new Date(Date.now() + n * 864e5).toISOString().slice(0, 10);
const freeDay = (from) => { let n = from; while (bookedDays.has(inDays(n))) n++; bookedDays.add(inDays(n)); return inDays(n); };
const holiday = freeDay(40);
await studio.call('POST', '/v1/studio/blocks', { from: holiday, to: holiday, note: 'Convenção de tatuagem' });
const dentist = freeDay(44);
await studio.call('POST', '/v1/studio/blocks', { from: dentist, to: dentist, fromTime: '14:00', toTime: '16:00', note: 'Dentista' });
const statement = await studio.call('GET', '/v1/studio/fee/statement');
const oldest = statement.charges?.at(-1);
if (oldest) await studio.call('POST', `/v1/studio/fee/charges/${oldest.id}/pay`, { note: 'Pago no Pix' });
booking(`INSERT INTO pilot_access (email, status, requested_at, decided_at) VALUES
  ('quer-entrar@nankora.test', 'Pending', now() - interval '2 days', NULL),
  ('acesso-revogado@nankora.test', 'Revoked', now() - interval '20 days', now() - interval '5 days')`);

// Direto no banco: pelo chat de verdade precisaria de chave do modelo e passaria pelo CAPTCHA.
console.log('conversa com o assistente…');
const turns = JSON.stringify([
  { role: 'user', content: 'Quero uma constelação pequena no pescoço, 4 por 6 cm, sem cor. Dói muito?' },
  { role: 'assistant', content: 'O pescoço costuma ser sensível, mas a peça é pequena e rápida. Montei o resumo da sua ideia para o pedido.' },
]);
const summary = JSON.stringify({ idea: 'Constelação pequena', bodyPart: 'pescoco', widthCm: 4, heightCm: 6, color: false, shading: false });
sql('nankora_assistant', `INSERT INTO conversations (tenant_id, id, turns, summary) VALUES ('${ana}', '${randomUUID()}', '${turns}', '${summary}')`);

console.log('esperando os prazos vencerem (até 90 s)…');
for (let i = 0; i < 18; i++) {
  if (booking(`select count(*) from orders where status in ('Vencido', 'Expirado')`) === '2') break;
  await sleep(5000);
}

console.log('\nPedidos por situação:');
console.log(booking('select status, count(*) from orders group by 1 order by 1').replaceAll('|', ': '));
console.log(`\nPronto. Tatuadora: ${tattooerEmail}. Clientes: <nome>@nankora.test. Senha de todos: ${password}`);
