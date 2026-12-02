// Synthetic OR08 inputs with known truth. Invented merchant, products and numbers; never a real receipt or label photo.
// The images are rendered by a local headless Chrome (no automation library) so the truth boxes are measured, not guessed.
// Usage: node synthetic-fixtures.mjs <out dir>   (BBASKET_SMOKE_CHROME overrides the browser path)
import { execFile } from 'node:child_process';
import { existsSync } from 'node:fs';
import { mkdir, mkdtemp, readFile, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { promisify } from 'node:util';

const execFileAsync = promisify(execFile);

export const RECEIPT_TRUTH = {
  header: { merchant: 'SUPERMERCATO PROVA', date: '2026-11-12', time: '10:42', number: '0042-0123', currency: 'EUR', total: '6.55' },
  items: [
    { description: 'LATTE INTERO 1L', amount: '1.29' },
    { description: 'PANE COMUNE 500G', amount: '2.40' },
    { description: 'MELE GOLDEN', amount: '1.96' },
    { description: 'PASTA FUSILLI 500G', amount: '1.10' },
  ],
  discounts: [{ description: 'SCONTO PASTA', amount: '-0.20' }],
};

// Printed rows, top to bottom. printedAmount is the amount exactly as printed (decimal comma).
const RECEIPT_ROWS = [
  { text: 'SUPERMERCATO PROVA SRL', align: 'center', bold: true },
  { text: 'VIA INVENTATA 1 00000 CITTA', align: 'center' },
  { text: 'P.IVA 00000000000', align: 'center' },
  { text: '--------------------------------', align: 'center' },
  { text: 'LATTE INTERO 1L                 1,29', printedAmount: '1,29' },
  { text: 'PANE COMUNE 500G                2,40', printedAmount: '2,40' },
  { text: 'MELE GOLDEN KG 0,850 X 2,30     1,96', printedAmount: '1,96' },
  { text: 'PASTA FUSILLI 500G              1,10', printedAmount: '1,10' },
  { text: 'SCONTO PASTA                   -0,20', printedAmount: '-0,20' },
  { text: '--------------------------------', align: 'center' },
  { text: 'TOTALE EURO                     6,55', printedAmount: '6,55', bold: true },
  { text: 'CONTANTI                       10,00', printedAmount: '10,00' },
  { text: 'RESTO                           3,45', printedAmount: '3,45' },
  { text: '--------------------------------', align: 'center' },
  { text: 'DOC. N. 0042-0123', align: 'center' },
  { text: 'DATA 12/11/2026 ORE 10:42', align: 'center' },
];

export const LABEL_TRUTH = {
  per100g: {
    energy_kj: 1650, energy_kcal: 390, fat: 12.0, saturated_fat: 3.5, carbohydrate: 58.0, sugars: 21.0, fibre: 4.5, protein: 8.2, salt: 0.6,
  },
};

const LABEL_ROWS = [
  { text: 'INFORMAZIONI NUTRIZIONALI', bold: true },
  { text: 'Valori medi per 100 g' },
  { text: 'Energia                1650 kJ / 390 kcal' },
  { text: 'Grassi                          12,0 g' },
  { text: '  di cui acidi grassi saturi     3,5 g' },
  { text: 'Carboidrati                     58,0 g' },
  { text: '  di cui zuccheri               21,0 g' },
  { text: 'Fibre                            4,5 g' },
  { text: 'Proteine                         8,2 g' },
  { text: 'Sale                            0,60 g' },
];

const html = (rows, { width, height, font, padding, lineHeight, background }) => `<!doctype html><meta charset="utf-8">
<style>html,body{margin:0;background:${background};}#sheet{box-sizing:border-box;width:${width}px;height:${height}px;padding:${padding}px;font:${font} "Courier New",Courier,monospace;color:#111;overflow:hidden;}
.row{white-space:pre;line-height:${lineHeight}px;} .row span{display:inline-block;} .center{text-align:center;} .bold{font-weight:700;}</style>
<div id="sheet">${rows.map((row, index) => `<div class="row ${row.align === 'center' ? 'center' : ''} ${row.bold ? 'bold' : ''}"><span id="r${index}">${
  row.text.replace(/&/gu, '&amp;').replace(/</gu, '&lt;')}</span></div>`).join('')}</div>
<script>document.fonts.ready.then(() => { const out = document.createElement('pre'); out.id = 'boxes'; out.hidden = true;
out.textContent = JSON.stringify(Array.from(document.querySelectorAll('.row span')).map(el => { const r = el.getBoundingClientRect(); return [r.x, r.y, r.width, r.height]; }));
document.body.append(out); });</script>`;

function chromePath() {
  const candidates = [process.env.BBASKET_SMOKE_CHROME, 'C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe',
    'C:\\Program Files (x86)\\Google\\Chrome\\Application\\chrome.exe', '/usr/bin/google-chrome', '/usr/bin/chromium', '/usr/bin/chromium-browser',
    '/Applications/Google Chrome.app/Contents/MacOS/Google Chrome'].filter(Boolean);
  const found = candidates.find(path => existsSync(path));
  if (!found) throw new Error('Chrome or Chromium not found: set BBASKET_SMOKE_CHROME to its executable.');
  return found;
}

function pngSize(buffer) {
  if (buffer.readUInt32BE(0) !== 0x89504e47) throw new Error('Not a PNG screenshot.');
  return { width: buffer.readUInt32BE(16), height: buffer.readUInt32BE(20) };
}

// Plain headless Chrome (no automation library): one pass dumps the measured row rectangles, one pass takes the screenshot.
async function render(rows, options, imagePath) {
  const chrome = chromePath();
  const height = options.padding * 2 + rows.length * options.lineHeight;
  const sized = { ...options, height };
  const directory = await mkdtemp(join(tmpdir(), 'bbasket-or08-fixture-'));
  try {
    const file = join(directory, 'sheet.html');
    await writeFile(file, html(rows, sized));
    const url = pathToFileURL(file).href;
    const common = ['--headless=new', '--disable-gpu', '--hide-scrollbars', '--force-device-scale-factor=1', '--no-first-run',
      `--user-data-dir=${join(directory, 'profile')}`, `--window-size=${options.width},${height}`];
    const dom = (await execFileAsync(chrome, [...common, '--virtual-time-budget=3000', '--dump-dom', url], { maxBuffer: 16 * 1024 * 1024 })).stdout;
    const measured = /<pre id="boxes"[^>]*>(.*?)<\/pre>/su.exec(dom);
    if (!measured) throw new Error('Could not measure the synthetic rows.');
    const rectangles = JSON.parse(measured[1].replace(/&quot;/gu, '"'));
    await execFileAsync(chrome, [...common, `--screenshot=${imagePath}`, url]);
    const size = pngSize(await readFile(imagePath));
    if (size.width !== options.width || size.height !== height) {
      throw new Error(`Screenshot is ${size.width}x${size.height}, expected ${options.width}x${height}.`);
    }
    return rows.map((row, index) => ({
      text: row.text, printedAmount: row.printedAmount ?? null,
      box: { x: rectangles[index][0] / options.width, y: rectangles[index][1] / height,
        width: rectangles[index][2] / options.width, height: rectangles[index][3] / height },
    }));
  } finally {
    await rm(directory, { recursive: true, force: true });
  }
}

export async function buildFixtures(outDir) {
  await mkdir(outDir, { recursive: true });
  const receiptImage = join(outDir, 'synthetic-receipt.png');
  const labelImage = join(outDir, 'synthetic-label.png');
  const receiptRows = await render(RECEIPT_ROWS, { width: 640, font: '700 24px', padding: 28, lineHeight: 34, background: '#fbfbf7' }, receiptImage);
  const labelRows = await render(LABEL_ROWS, { width: 760, font: '500 24px', padding: 32, lineHeight: 40, background: '#ffffff' }, labelImage);
  await writeFile(join(outDir, 'synthetic-receipt.truth.json'), JSON.stringify({ ...RECEIPT_TRUTH, rows: receiptRows }, null, 2));
  await writeFile(join(outDir, 'synthetic-label.truth.json'), JSON.stringify({ ...LABEL_TRUTH, rows: labelRows }, null, 2));
  return { receiptImage, labelImage, receiptRows, labelRows };
}
if (import.meta.url === pathToFileURL(process.argv[1] ?? '').href) {
  const [outDir] = process.argv.slice(2);
  if (!outDir) throw new Error('Usage: node synthetic-fixtures.mjs <out dir>');
  const result = await buildFixtures(outDir);
  console.log(`Wrote ${result.receiptImage} (${result.receiptRows.length} rows) and ${result.labelImage} (${result.labelRows.length} rows).`);
}
