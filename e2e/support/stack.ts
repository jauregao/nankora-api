import { execFileSync, spawn, type ChildProcess } from 'node:child_process';
import { createWriteStream, mkdirSync, readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { test as base } from '@playwright/test';

export const root = fileURLToPath(new URL('../../', import.meta.url));

export const env = Object.fromEntries(
  readFileSync(`${root}.env`, 'utf8')
    .split(/\r?\n/)
    .filter((line) => line.includes('=') && !line.startsWith('#'))
    .map((line) => [line.slice(0, line.indexOf('=')), line.slice(line.indexOf('=') + 1)]),
);

type Name = 'Booking' | 'Notification' | 'Assistant' | 'Gateway' | 'Web';

/** O front fica no outro repositório: ao lado deste na máquina; no CI, onde WEB_DIR apontar. */
const webDir = process.env.WEB_DIR ?? `${root}../nankora-web`;

const services: Record<Name, { url?: string; ready: RegExp }> = {
  Booking: { url: 'http://localhost:5292', ready: /Application started/ },
  Notification: { url: 'http://localhost:5293', ready: /Application started/ },
  Assistant: { url: 'http://localhost:5294', ready: /Application started/ },
  Gateway: { url: 'http://localhost:5253', ready: /Application started/ },
  // O Angular avisa que compilou antes de abrir a porta; o endereço só sai quando ela já responde.
  Web: { ready: /Local.*http/ },
};

/** Liga e desliga os serviços .NET já compilados. A infraestrutura é a do Docker Compose. */
export class Stack {
  private readonly running = new Map<Name, ChildProcess>();

  async start(name: Name) {
    if (this.running.has(name)) return;
    mkdirSync(`${root}e2e/logs`, { recursive: true });
    const log = createWriteStream(`${root}e2e/logs/${name}.log`, { flags: 'a' });
    const child =
      name === 'Web'
        ? spawn(process.execPath, ['node_modules/@angular/cli/bin/ng.js', 'serve', '--port', '4200'], {
            cwd: webDir,
            env: { ...process.env, NG_CLI_ANALYTICS: 'false' },
          })
        : spawn('dotnet', [`bin/Debug/net10.0/Nankora.${name}.dll`], {
            cwd: `${root}src/Nankora.${name}`,
            env: {
              ...process.env,
              ASPNETCORE_ENVIRONMENT: 'Development',
              DOTNET_ENVIRONMENT: 'Development',
              ...(services[name].url ? { ASPNETCORE_URLS: services[name].url } : {}),
            },
          });
    this.running.set(name, child);

    await new Promise<void>((resolve, reject) => {
      const timer = setTimeout(() => reject(new Error(`${name} não iniciou; veja e2e/logs/${name}.log`)), 60_000);
      const read = (chunk: Buffer) => {
        log.write(chunk);
        if (services[name].ready.test(chunk.toString())) {
          clearTimeout(timer);
          resolve();
        }
      };
      child.stdout.on('data', read);
      child.stderr.on('data', read);
      child.on('exit', (code) => reject(new Error(`${name} saiu com código ${code}`)));
    });
  }

  async stop(name: Name) {
    const child = this.running.get(name);
    if (!child) return;
    this.running.delete(name);
    const exited = new Promise((resolve) => child.once('exit', resolve));
    child.kill();
    await exited;
  }

  async restart(name: Name) {
    await this.stop(name);
    await this.start(name);
  }

  async startAll() {
    await this.start('Booking');
    await this.start('Notification');
    await this.start('Assistant');
    await this.start('Gateway');
  }

  async stopAll() {
    await Promise.all([...this.running.keys()].map((name) => this.stop(name)));
  }

  compose(...args: string[]) {
    execFileSync('docker', ['compose', ...args], { cwd: root, stdio: 'ignore' });
  }
}

export const test = base.extend<object, { stack: Stack }>({
  stack: [
    async ({}, use) => {
      const stack = new Stack();
      await stack.startAll();
      await use(stack);
      await stack.stopAll();
    },
    { scope: 'worker', auto: true, timeout: 180_000 },
  ],
});

export { expect } from '@playwright/test';
