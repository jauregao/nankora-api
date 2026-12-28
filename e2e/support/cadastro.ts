import type { APIRequestContext, Page } from '@playwright/test';
import { mailpit, uniqueEmail, waitForEmail } from './api.ts';

// Cadastro de um tatuador pelas telas do Keycloak, com a confirmação lida no Mailpit.
export const password = 'uma-senha-de-teste';
export const newEmail = () => uniqueEmail().replace('cliente-', 'novo-');
export const slugOf = (email: string) => email.split('@')[0];

/** Só e-mail e nome: a senha é pedida depois que o e-mail é confirmado. */
export async function register(page: Page, email: string) {
  await page.goto('/register');
  await page.locator('#email').fill(email);
  await page.locator('#firstName').fill('Rafa');
  await page.locator('[type=submit]').click();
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
  await choosePassword(page);
  await page.waitForURL('http://localhost:4200/painel');
}
