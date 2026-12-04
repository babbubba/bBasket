// Verifica che nginx serva la shell dell'app su ogni percorso di src/app/routes.ts (deep link e refresh) e che l'elenco delle
// rotte in deploy/local/nginx.conf non abbia voci morte. L'elenco resta esplicito (nessun fallback generico): questo controllo
// impedisce che si allontani dalle rotte. Uso: node scripts/check-nginx-routes.mjs (eseguito da `npm run lint`).
import { readFile } from 'node:fs/promises';
import { fileURLToPath } from 'node:url';

const routesFile = fileURLToPath(new URL('../src/app/routes.ts', import.meta.url));
const nginxFile = fileURLToPath(new URL('../../../deploy/local/nginx.conf', import.meta.url));
const [routes, nginx] = await Promise.all([readFile(routesFile, 'utf8'), readFile(nginxFile, 'utf8')]);
const errors = [];

// Rotte: solo percorsi di primo livello; rotte annidate o caricate a parte richiedono di estendere questo controllo.
if (/\b(children|loadChildren)\s*:/.test(routes)) {
  errors.push('routes.ts usa children/loadChildren: estendere scripts/check-nginx-routes.mjs prima di aggiungerle.');
}
const paths = [...routes.matchAll(/\bpath:\s*'([^']*)'/g)].map(match => match[1]).filter(path => path !== '**');
if (!paths.length) errors.push('Nessuna rotta trovata in routes.ts.');
/** Un percorso d'esempio per ogni rotta: i parametri (`:id`) diventano un segmento qualsiasi. */
const samples = paths.map(path => ({
  path,
  url: '/' + path.split('/').map(segment => segment.startsWith(':') ? 'esempio-123' : segment).join('/'),
}));
for (const { path } of samples) {
  if (/[*?(]/.test(path)) errors.push(`Rotta non supportata dal controllo: '${path}'.`);
}

// nginx: le location che servono la shell (try_files /index.html), esatte o con espressione regolare.
const shell = body => /try_files\s+\/index\.html\b/.test(body);
const exact = [...nginx.matchAll(/location\s*=\s*(\S+)\s*\{([^}]*)\}/g)].filter(match => shell(match[2])).map(match => match[1]);
const patterns = [...nginx.matchAll(/location\s*~\s*(\S+)\s*\{([^}]*)\}/g)].filter(match => shell(match[2])).map(match => match[1]);
if (patterns.length !== 1) errors.push(`Attesa una sola location regex della shell in nginx.conf, trovate ${patterns.length}.`);
const pattern = patterns[0] ?? '';
const list = /^\^\/\(([^()]*)\)\$$/.exec(pattern);
if (pattern && !list) errors.push(`La location regex della shell deve avere la forma ^/(a|b|…)$: '${pattern}'.`);
const alternatives = list ? list[1].split('|') : [];
const whole = alternative => new RegExp(`^/(?:${alternative})$`);

// Ogni rotta servita da una location esatta o dalla regex.
for (const { path, url } of samples) {
  if (!exact.includes(url) && !alternatives.some(alternative => whole(alternative).test(url))) {
    errors.push(`Rotta '${path}' (${url}) non servita da nginx: aggiungerla alla location regex della shell.`);
  }
}
// Nessuna voce morta o doppia.
for (const alternative of alternatives) {
  const served = samples.filter(sample => whole(alternative).test(sample.url));
  if (!served.length) errors.push(`Voce morta nella regex di nginx: '${alternative}' non corrisponde a nessuna rotta.`);
  else if (served.every(sample => exact.includes(sample.url))) errors.push(`Voce doppia nella regex di nginx: '${alternative}' ha già una location esatta.`);
}
if (new Set(alternatives).size !== alternatives.length) errors.push('Voci ripetute nella regex della shell di nginx.');
for (const url of exact) {
  if (!samples.some(sample => sample.url === url)) errors.push(`Location esatta della shell senza rotta: '${url}'.`);
}

if (errors.length) {
  for (const error of errors) console.error(`check-nginx-routes: ${error}`);
  process.exit(1);
}
console.log(`check-nginx-routes: ${samples.length} rotte servite dalla shell (${exact.length} esatte, ${alternatives.length} nella regex).`);
