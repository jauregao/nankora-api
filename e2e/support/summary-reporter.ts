import { writeFileSync } from 'node:fs';
import type { FullResult, Reporter, TestCase, TestResult } from '@playwright/test/reporter';

/** Gera a tabela que o CI publica como comentário no pull request. */
export default class SummaryReporter implements Reporter {
  private readonly rows = new Map<string, { group: string; title: string; status: string }>();

  onTestEnd(test: TestCase, result: TestResult) {
    const status =
      result.status === 'passed' ? '✅ passou' :
      result.status === 'skipped' ? '⏭️ ainda não implementado' : '❌ falhou';
    this.rows.set(test.id, { group: test.parent.title, title: test.title, status });
  }

  onEnd(result: FullResult) {
    const lines = [`## Testes de comportamento: ${result.status === 'passed' ? 'passaram' : 'falharam'}`, ''];
    let group = '';
    for (const row of this.rows.values()) {
      if (row.group !== group) {
        group = row.group;
        lines.push('', `### ${group}`, '', '| Comportamento | Resultado |', '|---|---|');
      }
      lines.push(`| ${row.title} | ${row.status} |`);
    }
    writeFileSync(new URL('../summary.md', import.meta.url), lines.join('\n') + '\n');
  }
}
