import { randomBytes } from 'node:crypto';
import { payload, post, waitForEmail } from '../support/api.ts';
import { expect, test } from '../support/stack.ts';

test.describe('Observabilidade', () => {
  test.beforeAll(async ({ stack }) => stack.restart('Gateway'));

  test('um único trace vai do gateway ao envio do e-mail, passando pelo Kafka', async ({ page, request }, info) => {
    // O id do trace é escolhido aqui, para procurar exatamente esta requisição.
    const traceId = randomBytes(16).toString('hex');
    const data = payload();

    const created = await post(request, info, '/v1/public/ana/bookings', data, {
      traceparent: `00-${traceId}-${randomBytes(8).toString('hex')}-01`,
    });
    expect(created.status).toBe(201);
    await waitForEmail(request, data.clientEmail);

    await expect
      .poll(
        async () => {
          const response = await request.get(`http://localhost:3200/api/traces/${traceId}`);
          if (!response.ok()) return [];
          const trace = await response.json();
          return (trace.batches ?? trace.resourceSpans)
            .map((b: any) => b.resource.attributes.find((a: any) => a.key === 'service.name').value.stringValue)
            .filter((v: string, i: number, all: string[]) => all.indexOf(v) === i)
            .sort();
        },
        { timeout: 60_000 },
      )
      .toEqual(['nankora-booking', 'nankora-gateway', 'nankora-notification']);

    const panes = { a: { datasource: 'tempo', queries: [{ refId: 'A', queryType: 'traceql', query: traceId }], range: { from: 'now-1h', to: 'now' } } };
    await page.setViewportSize({ width: 1600, height: 2000 });
    await page.goto(`http://localhost:3000/explore?schemaVersion=1&orgId=1&panes=${encodeURIComponent(JSON.stringify(panes))}`);
    await expect(page.getByText('nankora-notification').first()).toBeVisible();
    await info.attach('trace no Grafana', { body: await page.screenshot(), contentType: 'image/png' });
  });
});
