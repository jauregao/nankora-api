import { createHmac } from 'node:crypto';
import type { Browser, Page } from '@playwright/test';
import { env, expect } from './stack.ts';

// A entrada da administração: realm próprio, senha e segundo fator (ADR 0033).

/** TOTP (RFC 6238) do segredo do usuário de desenvolvimento: SHA-1, 6 dígitos, 30 segundos. */
function totp(secret: string, window: number) {
  const counter = Buffer.alloc(8);
  counter.writeBigUInt64BE(BigInt(window));
  const digest = createHmac('sha1', secret).update(counter).digest();
  const offset = digest[digest.length - 1] & 15;
  return String((digest.readUInt32BE(offset) & 0x7fffffff) % 1_000_000).padStart(6, '0');
}

const currentWindow = () => Math.floor(Date.now() / 30_000);
let lastUsed = 0;

/** O Keycloak não aceita o mesmo código duas vezes: se a janela já foi usada, espera a próxima. */
async function freshCode(page: Page) {
  if (currentWindow() <= lastUsed) await page.waitForTimeout((lastUsed + 1) * 30_000 - Date.now() + 500);
  lastUsed = currentWindow();
  return totp(env.ADMIN_DEV_TOTP_SECRET, lastUsed);
}

export async function adminPage(browser: Browser): Promise<Page> {
  const context = await browser.newContext({ baseURL: 'http://nankora.localhost:4200', locale: 'pt-BR' });
  const page = await context.newPage();
  await page.goto('/admin');
  await page.getByRole('link', { name: 'Entrar' }).click();
  await page.locator('#username').fill('admin');
  await page.locator('#password').fill(env.DEV_USER_PASSWORD);
  await page.locator('#kc-login').click();
  await page.locator('#otp').fill(await freshCode(page));
  await page.locator('#kc-login').click();
  await expect(page.getByRole('heading', { name: 'Visão geral' })).toBeVisible();
  return page;
}
