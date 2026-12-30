import { readFileSync } from 'node:fs';
import type { Page, TestInfo } from '@playwright/test';
import { confirmEmail, createStudio, newEmail, register, slugOf } from '../support/cadastro.ts';
import { expect, root, test } from '../support/stack.ts';

// Formulário de liberação do estúdio: preencher pela metade, voltar, completar e publicar.
test.use({ baseURL: 'http://nankora.localhost:4200', locale: 'pt-BR' });

const heading = (page: Page, name: string) => page.getByRole('heading', { name, exact: true });
const field = (page: Page, name: string) => page.locator(`[name="${name}"]`);
const next = (page: Page, label = 'Continuar') => page.getByRole('button', { name: label, exact: true }).click();
const shot = async (page: Page, info: TestInfo, name: string) =>
  info.attach(name, { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });

async function newStudio(page: Page, request: Parameters<typeof confirmEmail>[1]) {
  const email = newEmail();
  await register(page, email);
  await confirmEmail(page, request, email);
  await createStudio(page);
  await expect(heading(page, 'Seu estúdio')).toBeVisible();
  return { email, slug: slugOf(email) };
}

test.beforeEach(async ({ stack }) => {
  await stack.start('Web');
});

test.describe('Liberação: caminho feliz', () => {
  test('preencher metade, sair, voltar, continuar e publicar', async ({ page, request }, info) => {
    const { slug } = await newStudio(page, request);
    await field(page, 'displayName').fill('Corvo Tattoo');
    await field(page, 'city').fill('Recife');
    await expect(page.getByText('Disponível')).toBeVisible();
    await page.locator('input[type=file]').setInputFiles({
      name: 'logo.png',
      mimeType: 'image/png',
      buffer: Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhWpVHwAAAABJRU5ErkJggg==', 'base64'),
    });
    await expect(page.getByAltText('Foto ou logo do estúdio')).toBeVisible();
    await shot(page, info, 'etapa 1');
    await next(page);
    await field(page, 'minimumPrice').fill('200');
    await field(page, 'pricePerCm2').fill('4');
    await expect(page.getByText('R$ 510 a R$ 690')).toBeVisible();
    await shot(page, info, 'etapa 2 com o teste da tabela');
    await next(page);
    await field(page, 'pixName').fill('Marina Alves');
    await page.getByRole('button', { name: 'Continuar depois' }).click();
    await expect(heading(page, 'Guardamos tudo')).toBeVisible();

    await page.goto('/painel/precos');
    await expect(heading(page, 'Falta pouco para abrir sua agenda')).toBeVisible();
    expect((await request.get(`/v1/public/${slug}`)).status()).toBe(404);
    await shot(page, info, 'painel bloqueado');
    await next(page, 'Continuar de onde parei');
    await expect(heading(page, 'Sinal e Pix')).toBeVisible();
    await expect(field(page, 'pixName')).toHaveValue('Marina Alves');

    await page.getByRole('radio', { name: 'E-mail' }).check({ force: true });
    await field(page, 'pixKey').fill('pix@exemplo.com');
    await shot(page, info, 'etapa 3');
    await next(page);
    await page.getByRole('switch', { name: 'Terça' }).check();
    await shot(page, info, 'etapa 4');
    await next(page);
    await page.getByRole('button', { name: 'Usar texto modelo para antes' }).click();
    await shot(page, info, 'etapa 5');
    await next(page);
    await page.getByRole('button', { name: '+ Adicionar pergunta' }).click();
    await page.getByLabel('Pergunta 1').fill('Dói muito?');
    await page.getByLabel('Resposta 1').fill('Depende do local.');
    await shot(page, info, 'etapa 6');
    await next(page, 'Revisar');

    const send = page.getByRole('button', { name: 'Enviar e abrir minha página' });
    await expect(send).toBeDisabled();
    await page.getByRole('checkbox', { name: 'Conferi minha chave Pix e meus preços.' }).check();
    await expect(send).toBeEnabled();
    await shot(page, info, 'revisão');
    await send.click();
    await expect(heading(page, 'Sua página está no ar')).toBeVisible();
    await shot(page, info, 'página no ar');
    await next(page, 'Ir para o painel');

    await expect(page.getByRole('heading', { name: 'Nenhum horário hoje' })).toBeVisible();

    // Depois de publicado, o que foi respondido é editado por partes em Configurações.
    await page.goto('/painel/configuracoes');
    const profile = page.getByRole('form', { name: 'Perfil' });
    await expect(profile.getByLabel('Cidade')).toHaveValue(/.+/);
    await profile.getByLabel('WhatsApp').fill('(19) 90000-0000');
    await profile.getByRole('button', { name: 'Salvar perfil' }).click();
    await expect(profile.getByRole('status')).toHaveText('Salvo.');
    await page.getByRole('button', { name: 'Editar horários' }).click();
    await page.getByRole('button', { name: 'Salvar horários' }).click();
    await expect(page.getByRole('form', { name: 'Horários' }).getByRole('status')).toHaveText('Salvo.');
    await page.reload();
    await expect(profile.getByLabel('WhatsApp')).toHaveValue('(19) 90000-0000');
    await shot(page, info, 'configurações');
    await page.setViewportSize({ width: 390, height: 844 });
    await shot(page, info, 'configurações no celular');
    await page.setViewportSize({ width: 1280, height: 720 });
    await page.getByRole('link', { name: 'Trocar senha' }).click();
    await expect(page.locator('#password-new')).toBeVisible();
    expect((await request.get(`/v1/public/${slug}`)).status()).toBe(200);
    await page.goto(`http://${slug}.nankora.localhost:4200/`);
    await expect(page.getByText('Corvo Tattoo').first()).toBeVisible();
    await shot(page, info, 'página pública');

    // A chave Pix e o nome de quem recebe não vão para o log.
    const log = readFileSync(`${root}e2e/logs/Booking.log`, 'utf8');
    expect(log).not.toContain('pix@exemplo.com');
    expect(log).not.toContain('Marina Alves');
  });
});

test.describe('Liberação: casos de borda', () => {
  test('incompleto não libera e a revisão leva ao que falta', async ({ page, request }, info) => {
    await newStudio(page, request);
    for (const label of ['Continuar', 'Continuar', 'Continuar', 'Continuar', 'Continuar', 'Revisar']) await next(page, label);

    await expect(page.getByText(/Faltam? \d+ (item|itens) obrigatórios? para enviar\./)).toBeVisible();
    await expect(page.getByRole('button', { name: 'Enviar e abrir minha página' })).toBeDisabled();
    await shot(page, info, 'falta preencher');
    await page.getByRole('button', { name: 'Preencher agora' }).first().click();
    await expect(heading(page, 'Seu estúdio')).toBeVisible();
  });

  test('endereço reservado ou de outro estúdio é avisado na hora', async ({ page, request }, info) => {
    await newStudio(page, request);
    await field(page, 'slug').fill('admin');
    await expect(page.getByText('Esse endereço é reservado.')).toBeVisible();
    await field(page, 'slug').fill('ana');
    await expect(page.getByText('Já está em uso.')).toBeVisible();
    await shot(page, info, 'endereço em uso');
  });

  test('o formulário cabe no celular', async ({ page, request }, info) => {
    await newStudio(page, request);
    await page.setViewportSize({ width: 360, height: 740 });
    for (let step = 1; step <= 4; step++) {
      await expect(page.getByText(`Etapa ${step} de 7`)).toBeVisible();
      expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(360);
      await shot(page, info, `celular, etapa ${step}`);
      await next(page);
    }
  });
});

test.describe('Liberação: segurança', () => {
  test('sem sessão o rascunho responde 401', async ({ request }) => {
    expect((await request.get('/v1/studio/onboarding')).status()).toBe(401);
  });

  test('salvar sem o cabeçalho anti-CSRF é recusado', async ({ page, request }) => {
    await newStudio(page, request);
    const response = await page.request.put('/v1/studio/onboarding', { data: { step: 1, data: {} } });
    expect(response.ok()).toBe(false);
  });
});

test.describe('Liberação: falhas', () => {
  test('com o serviço fora, avisa, mantém o texto e salva ao tentar de novo', async ({ page, request, stack }, info) => {
    await newStudio(page, request);
    await stack.stop('Booking');
    await field(page, 'city').fill('Olinda');
    await expect(page.getByText('Não deu para salvar.')).toBeVisible();
    await expect(field(page, 'city')).toHaveValue('Olinda');
    await shot(page, info, 'não salvou');

    await stack.start('Booking');
    await page.getByRole('button', { name: 'Tentar de novo' }).click();
    await expect(page.getByText(/Salvo automaticamente às/)).toBeVisible();
    await page.reload();
    await next(page, 'Continuar de onde parei');
    await expect(field(page, 'city')).toHaveValue('Olinda');
  });
});
