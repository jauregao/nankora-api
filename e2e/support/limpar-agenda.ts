import { execFileSync } from 'node:child_process';
import { root } from './stack.ts';

/** Apaga as reservas de execuções anteriores: a agenda não aceita sobreposição, e os testes usam datas fixas. */
export default function limparAgenda() {
  const psql = ['compose', 'exec', '-T', 'postgres', 'psql', '-U', 'nankora', '-d', 'nankora_booking'];
  const sql = "DO $$ BEGIN IF to_regclass('public.bookings') IS NOT NULL THEN TRUNCATE bookings; END IF; "
    + "IF to_regclass('public.idempotency_keys') IS NOT NULL THEN TRUNCATE idempotency_keys; END IF; END $$";
  execFileSync('docker', [...psql, '-v', 'ON_ERROR_STOP=1', '-c', sql], { cwd: root, stdio: 'inherit' });
}
