import assert from 'node:assert/strict';
import { mkdir } from 'node:fs/promises';
import { join } from 'node:path';
import { api, createUiClient, launchChrome, loadAccount, loadStack, readJson, writeJson } from './ui-stack-client.mjs';

const viewports = [
  { width: 1440, height: 900 }, { width: 1920, height: 1080 }, { width: 768, height: 1024 },
  { width: 390, height: 844 }, { width: 375, height: 812 },
];

// `settled` è la rotta attesa dopo le guardie: i percorsi legacy /acquisti e /mercato
// sono redirect verso l'ambito corrispondente di /prezzi, quindi l'URL finale non è quello richiesto.
async function open(page, origin, path, heading, settled = path) {
  const url = new URL(path, origin).href;
  const navigation = await page.goto(url, { waitUntil: 'domcontentloaded' });
  assert.equal(navigation?.status(), 200, 'UI route HTML');
  await page.getByRole('heading', { name: heading, exact: true }).first().waitFor();
  assert.equal(page.url(), new URL(settled, origin).href, 'UI route after app guards');
}

async function waitForRender(page, theme) {
  const dark = theme === 'dark';
  await page.waitForFunction(value => document.documentElement.classList.contains('ion-palette-dark') === value, dark);
  await page.evaluate(async () => {
    await document.fonts.ready;
    await new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)));
  });
}

async function capture(stack, playwrightModule, baseline) {
  const seed = await readJson(join(stack.dataDirectory, 'seed-ui.json'));
  assert.equal(seed.project, stack.project, 'seed belongs to the running UI project');
  assert.match(seed.detailedReceiptId, /^[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/i, 'seeded receipt id');
  await createUiClient(stack).request(`${api}/ready`); // Check the private CA before launching Chromium with the leaf pin.
  const account = await loadAccount(stack, 'a');
  const detail = `/?scontrino=${seed.detailedReceiptId}`;
  const report = { project: stack.project, mode: baseline ? 'baseline' : 'redesign', createdAt: new Date().toISOString(), shots: [] };
  const output = join(stack.dataDirectory, 'shots', report.createdAt.replace(/[:.]/g, '-'));
  await mkdir(output, { recursive: true });

  const routes = [
    ...(baseline ? [] : [['panoramica', '/', 'Panoramica']]),
    ['scontrini', baseline ? '/' : '/?vista=scontrini', /^(I miei scontrini|Scontrini)$/],
    ['acquisisci', baseline ? '/' : '/?vista=acquisisci', baseline ? 'I miei scontrini' : 'Acquisisci scontrino'],
    ['revisione', detail, 'Quadratura'],
    ['spesa', '/spesa', 'La mia spesa'],
    ['acquisti', '/acquisti', 'Prezzi', '/prezzi?ambito=personali'],
    ['mercato', '/mercato', 'Prezzi', '/prezzi?ambito=mercato'],
    ['catalogo', '/catalogo', /^(Catalogo|Prodotti)$/],
    ['nutrizione', '/nutrizione', 'Nutrizione'],
    ['proposte', '/proposte', /^((Le mie )?[Pp]roposte)$/],
    ['revisione-catalogo', '/revisione-catalogo', /^Revisione( del)? catalogo$/],
    ['admin-ai', '/admin/ai', /^(Modelli AI per specialista|Amministrazione AI)$/],
    ['impostazioni', '/impostazioni', /^(Condivisione contributi|Impostazioni)$/],
  ];
  const browser = await launchChrome(playwrightModule, stack);
  try {
    for (const viewport of viewports) {
      for (const theme of ['light', 'dark']) {
        const mobile = viewport.width < 600;
        const context = await browser.newContext({ viewport, colorScheme: theme, isMobile: mobile, hasTouch: mobile,
          deviceScaleFactor: 1, locale: 'it-IT', timezoneId: 'Europe/Rome', serviceWorkers: 'block' });
        let failed = false;
        try {
          await context.route('**/*', route => new URL(route.request().url()).origin === stack.origin
            ? route.continue() : route.abort());
          await context.addInitScript(preference => localStorage.setItem('bbasket.theme', preference), theme);
          const page = await context.newPage();
          page.setDefaultTimeout(10_000);
          let scriptErrors = 0;
          let serverErrors = 0;
          page.on('pageerror', () => scriptErrors++);
          page.on('response', response => { if (response.status() >= 500) serverErrors++; });

          async function record(name, screenshot) {
            const row = { page: name, theme, ...viewport };
            const initialScriptErrors = scriptErrors;
            const initialServerErrors = serverErrors;
            try {
              await screenshot();
              await waitForRender(page, theme);
              assert.equal(scriptErrors, initialScriptErrors, 'page JavaScript errors');
              assert.equal(serverErrors, initialServerErrors, 'server errors during capture');
              const layout = await page.evaluate(() => {
                const overflow = element => element ? Math.max(0, element.scrollWidth - element.clientWidth) : 0;
                const scrolling = document.querySelector('ion-content')?.shadowRoot?.querySelector('.inner-scroll');
                return { layoutWidth: document.documentElement.clientWidth,
                  horizontalOverflow: Math.max(overflow(document.documentElement), overflow(scrolling)) };
              });
              Object.assign(row, layout);
              row.file = `${name}-${viewport.width}-${theme}.png`;
              await page.screenshot({ path: join(output, row.file), animations: 'disabled', caret: 'hide' });
              row.status = 'PASS';
            } catch (error) {
              failed = true;
              row.status = 'FAIL';
              row.error = error.name; // Playwright diagnostics may contain form values. Keep the report free of browser logs.
              console.error(`${name} ${viewport.width} ${theme}: ${error.name}`);
            }
            report.shots.push(row);
          }

          await record('accedi', async () => {
            await open(page, stack.origin, '/accedi', 'Accedi');
            assert.ok(await page.evaluate(() => window.isSecureContext), 'trusted UI HTTPS context');
          });
          if (failed) continue;

          try {
            await page.getByLabel('Email', { exact: true }).fill(account.email);
            await page.getByLabel('Password', { exact: true }).fill(account.password);
            const authenticated = page.waitForResponse(item => new URL(item.url()).pathname === `${api}/auth/session`
              && item.request().method() === 'POST');
            await page.getByRole('button', { name: 'Accedi', exact: true }).click();
            assert.equal((await authenticated).status(), 204, 'synthetic account browser login');
            await page.waitForURL(new URL('/', stack.origin).href);
          } catch {
            failed = true;
            report.shots.push({ page: 'accesso', theme, ...viewport, status: 'FAIL' });
            console.error(`accesso ${viewport.width} ${theme}: accesso sintetico fallito.`);
            continue;
          }

          for (const [name, path, heading, settled] of routes) {
            await record(name, async () => {
              await open(page, stack.origin, path, heading, settled);
              if (baseline && name === 'acquisisci') {
                await page.getByRole('button', { name: 'Acquisisci foto', exact: true }).click();
                await page.getByRole('heading', { name: 'Acquisisci scontrino', exact: true }).waitFor();
              }
              if (name === 'scontrini') await page.getByText('Market Alfa', { exact: true }).filter({ visible: true }).first().waitFor();
              if (name === 'revisione' && (baseline || viewport.width >= 1024)) {
                await page.getByRole('img', { name: /^Originale pagina 1$/ }).waitFor();
                await page.waitForFunction(() => Array.from(document.images)
                  .some(image => image.alt === 'Originale pagina 1' && image.complete && image.naturalWidth > 0));
              }
              // Ambito «I miei prezzi»: l'intestazione «Prezzi» è comune ai due ambiti,
              // quindi l'ambito si riconosce dai propri filtri.
              if (name === 'acquisti') await page.locator('form[aria-label="Filtri dei miei prezzi"]').waitFor();
              if (name === 'mercato') {
                await page.locator('section[aria-label="Cerca un prodotto nel catalogo"]').waitFor();
                // Il seed pubblica le osservazioni su una famiglia merceologica, non su un prodotto specifico.
                await page.getByRole('combobox', { name: 'Cerca per', exact: true }).selectOption('family');
                await page.getByRole('searchbox', { name: 'Nome del prodotto', exact: true }).fill(seed.merchandiseName);
                await page.getByRole('button', { name: 'Cerca nel catalogo', exact: true }).click();
                // Il nome cercato può corrispondere a più famiglie: scegli la prima voce reale
                // invece di affidarsi alla selezione automatica del risultato unico.
                const choice = page.getByRole('combobox', { name: 'Risultati', exact: true });
                await choice.waitFor();
                await choice.selectOption({ index: 1 });
                await page.getByRole('button', { name: 'Mostra prezzi', exact: true }).click();
                await page.getByRole('heading', { name: 'Osservazioni condivise', exact: true }).waitFor();
              }
              if (name === 'catalogo') {
                await page.getByRole('searchbox', { name: 'Nome o alias', exact: true }).fill(seed.productName);
                await page.getByRole('button', { name: 'Cerca', exact: true }).click();
                await page.getByText(seed.productName, { exact: true }).first().waitFor();
              }
              if (name === 'spesa') await page.getByText(/Market Alfa/).filter({ visible: true }).first().waitFor();
            });
          }
        } finally {
          await context.close();
          await writeJson(join(output, 'report.json'), report);
          if (failed) process.exitCode = 1;
        }
      }
    }
  } finally { await browser.close(); }
  console.log(`Catture ${report.shots.filter(row => row.status === 'PASS').length}/${report.shots.length}: ${output}`);
}

try {
  const [path, playwrightModule] = process.argv.slice(2).filter(argument => argument !== '--baseline');
  await capture(await loadStack(path), playwrightModule, process.argv.includes('--baseline'));
} catch (error) {
  console.error(error.message);
  process.exitCode = 1;
}
