import { execFileSync } from 'node:child_process';
import type { APIRequestContext, Page } from '@playwright/test';
import { mailpit, uniqueEmail, waitForEmail } from './api.ts';
import { root } from './stack.ts';

// Cadastro de um tatuador pelas telas do Keycloak, com a confirmação lida no Mailpit.
export const password = 'uma-senha-de-teste';
export const newEmail = () => uniqueEmail().replace('cliente-', 'novo-');
export const slugOf = (email: string) => email.split('@')[0];

/** Convida direto no banco: a tela de administração é testada em 13-piloto. O e-mail é sempre um gerado aqui. */
export function invite(email: string) {
  execFileSync(
    'docker',
    ['compose', 'exec', '-T', 'postgres', 'psql', '-U', 'nankora', '-d', 'nankora_booking', '-c',
      `INSERT INTO pilot_access (email, status, requested_at) VALUES ('${email}', 'Approved', now()) ON CONFLICT DO NOTHING`],
    { cwd: root, stdio: 'ignore' },
  );
}

/** Nome, e-mail, senha e o aceite dos termos, tudo na mesma tela. */
export async function register(page: Page, email: string, { invited = true } = {}) {
  if (invited) invite(email);
  // Quem se cadastra aqui é tatuador: a volta é para o painel.
  await page.goto('/register?returnUrl=/painel');
  await page.locator('#email').fill(email);
  await fillSignup(page, email, 'Rafa');
}

export async function fillSignup(page: Page, email: string, name: string, secret = password) {
  await page.locator('#firstName').fill(name);
  await page.locator('#email').fill(email);
  await page.locator('#password').fill(secret);
  await page.locator('#termsAccepted').check();
  await page.locator('#kc-submit').click();
}

export async function choosePassword(page: Page, secret = password) {
  await page.locator('#password-new').fill(secret);
  await page.locator('#password-confirm').fill(secret);
  await page.locator('[type=submit]').click();
}

/** O link que o Keycloak mandou para aquele endereço. */
export async function linkSentTo(request: APIRequestContext, email: string) {
  const message = await waitForEmail(request, email);
  const full = await (await request.get(`${mailpit}/api/v1/message/${message.ID}`)).json();
  return (full.Text as string).match(/http:\/\/localhost:8080\/\S+/)![0];
}

export async function confirmEmail(page: Page, request: APIRequestContext, email: string) {
  await page.goto(await linkSentTo(request, email));
  await page.waitForURL('http://nankora.localhost:4200/painel');
}

/** Quem tatua cria o estúdio pelo botão do painel; antes disso a conta é só de cliente. */
export async function createStudio(page: Page) {
  await page.getByRole('button', { name: 'Criar meu estúdio' }).click();
}
