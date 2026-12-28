// Espera o CI do commit atual, baixa as evidências e abre o relatório do Playwright.
// Uso, na raiz do repositório: node .claude/skills/validar-entrega/scripts/evidencias.mjs [--sem-abrir]
import { execFileSync, spawn, spawnSync } from 'node:child_process';
import { existsSync, mkdtempSync, readFileSync, writeSync } from 'node:fs';
import { createServer } from 'node:net';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';

const ARTIFACT = 'evidencias-e2e';

// Escrita direta: enquanto um comando filho roda, o console.log pode ficar preso no buffer.
const say = (text) => writeSync(1, `${text}\n`);
const run = (command, args) => execFileSync(command, args, { encoding: 'utf8' }).trim();
const fail = (message) => {
  console.error(message);
  process.exit(1);
};

const root = run('git', ['rev-parse', '--show-toplevel']);
const playwright = resolve(root, 'e2e/node_modules/@playwright/test/cli.js');
if (!existsSync(playwright)) fail('Playwright não instalado: rode "npm ci" dentro de e2e.');

const commit = run('git', ['rev-parse', 'HEAD']);

// Logo depois do push a execução pode demorar alguns segundos para aparecer.
let execution;
for (let attempt = 0; attempt < 12 && !execution; attempt++) {
  if (attempt > 0) await new Promise((done) => setTimeout(done, 5000));
  [execution] = JSON.parse(run('gh', ['run', 'list', '--workflow', 'CI', '--commit', commit, '--limit', '1', '--json', 'databaseId,url']));
}
if (!execution) fail(`Nenhuma execução do CI para o commit ${commit}. Ele foi enviado e tem PR aberto?`);

say(`Esperando o CI: ${execution.url}`);
const id = String(execution.databaseId);
const passed = spawnSync('gh', ['run', 'watch', id, '--exit-status', '--interval', '30'], { stdio: 'ignore' }).status === 0;

// As evidências são publicadas mesmo quando os testes falham.
const folder = mkdtempSync(join(tmpdir(), 'nankora-evidencias-'));
const download = spawnSync('gh', ['run', 'download', id, '--name', ARTIFACT, '--dir', folder], { stdio: 'inherit' });
if (download.status !== 0) fail(`Não há artifact "${ARTIFACT}": o CI parou antes dos testes. Veja: gh run view ${id} --log-failed`);

const summary = join(folder, 'summary.md');
say(existsSync(summary) ? readFileSync(summary, 'utf8') : 'Sem summary.md no artifact.');
say(`CI: ${passed ? 'passou' : 'FALHOU'}\nPasta das evidências: ${folder}`);

const report = join(folder, 'report');
if (!existsSync(join(report, 'index.html'))) fail('O artifact não tem o relatório HTML.');

if (process.argv.includes('--sem-abrir')) process.exit(passed ? 0 : 1);

// A porta padrão (9323) pode estar ocupada por um relatório aberto antes.
const port = await new Promise((done) => {
  const probe = createServer().listen(0, 'localhost', () => {
    const { port } = probe.address();
    probe.close(() => done(port));
  });
});

// Abre o navegador e serve o relatório num processo à parte, para este script terminar. O Playwright é o do repositório.
const server = spawn(process.execPath, [playwright, 'show-report', report, '--port', String(port)], {
  cwd: resolve(root, 'e2e'),
  detached: true,
  stdio: 'ignore',
  windowsHide: true,
});
server.unref();
say(`Relatório em http://localhost:${port}. Para encerrar o servidor: node -e "process.kill(${server.pid})"`);
process.exit(passed ? 0 : 1);
