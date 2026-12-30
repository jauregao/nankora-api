import dns from 'node:dns';

// O navegador resolve `*.localhost` sozinho; o Node, que faz as chamadas diretas dos testes, nem sempre.
const local = (host: string) => (host.endsWith('.localhost') ? 'localhost' : host);
const lookup = dns.lookup;
dns.lookup = ((host: string, ...rest: unknown[]) =>
  (lookup as (...args: unknown[]) => void)(local(host), ...rest)) as typeof dns.lookup;
const promised = dns.promises.lookup;
dns.promises.lookup = ((host: string, ...rest: unknown[]) =>
  (promised as (...args: unknown[]) => Promise<unknown>)(local(host), ...rest)) as typeof dns.promises.lookup;
