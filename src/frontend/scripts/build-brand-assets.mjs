// Rasterizza gli SVG di public/brand in PNG/ICO. Uso:
//   node scripts/build-brand-assets.mjs <percorso playwright-core/index.mjs>   (oppure ENV PLAYWRIGHT_MODULE)
// Nessuna dipendenza nel package.json. Output deterministico (Chromium headless).
import { readFile, writeFile } from 'node:fs/promises';
import { dirname, join } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';

const root = join(dirname(fileURLToPath(import.meta.url)), '..', 'public');
const modulePath = process.argv[2] ?? process.env.PLAYWRIGHT_MODULE;
if (!modulePath) throw new Error('Passare il percorso di playwright-core/index.mjs come argomento o PLAYWRIGHT_MODULE');
const { chromium } = await import(pathToFileURL(modulePath).href);
const browser = await chromium.launch(process.env.BBASKET_CHROMIUM_PATH ? { executablePath: process.env.BBASKET_CHROMIUM_PATH } : { channel: process.env.BBASKET_SMOKE_CHROME_CHANNEL ?? 'chromium' });
const page = await browser.newPage();
const svg = name => readFile(join(root, name), 'utf8');
const glyph = (color, scale, offset) =>
  `<g transform="translate(${offset} ${offset}) scale(${scale}) translate(-6.5 3)" fill="none" stroke="${color}" stroke-linecap="round" stroke-linejoin="round">` +
  `<path d="M30 12V82H60Q74 82 77.5 69L82 51Q83.5 43 76 43H30" stroke-width="12"/><path d="M45 55V70M57 55V70M69 55V66" stroke-width="5"/></g>`;
const full = glyph2 => `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 512 512"><rect width="512" height="512" fill="#F97316"/>${glyph2}</svg>`;

async function png(markup, size, out, transparent = true) {
  await page.setViewportSize({ width: size, height: size });
  await page.setContent(`<style>html,body{margin:0;background:transparent}svg{width:${size}px;height:${size}px;display:block}</style>${markup}`);
  const buffer = await page.screenshot({ omitBackground: transparent, clip: { x: 0, y: 0, width: size, height: size } });
  await writeFile(join(root, out), buffer);
  return buffer;
}

const app = await svg('brand/app-icon.svg');
await png(app, 192, 'icons/icon-192.png');
await png(app, 512, 'icons/icon-512.png');
// maskable: fondo pieno a tutto campo, glifo entro ~62% centrale (safe area)
const maskable = full(glyph('#171717', 2.7, 121));
await png(maskable, 192, 'icons/icon-maskable-192.png', false);
await png(maskable, 512, 'icons/icon-maskable-512.png', false);
// apple touch: quadrato pieno, iOS applica la maschera
await png(full(glyph('#171717', 3.4, 86)), 180, 'icons/apple-touch-icon-180.png', false);
// Android adaptive (sorgenti raster 432 foreground/monochrome, 108 base)
for (const name of ['foreground', 'monochrome', 'background']) {
  const s = await svg(`brand/android/${name}.svg`);
  await png(s, 432, `brand/android/${name}-432.png`);
  await png(s, 108, `brand/android/${name}-108.png`);
}
// favicon.ico (PNG embedded, 16/32/48)
const fav = await svg('favicon.svg');
const sizes = [16, 32, 48];
const images = [];
for (const size of sizes) images.push(await png(fav, size, `icons/.fav-${size}.png`));
const header = Buffer.alloc(6 + 16 * sizes.length);
header.writeUInt16LE(1, 2);
header.writeUInt16LE(sizes.length, 4);
let offset = header.length;
sizes.forEach((size, i) => {
  const e = 6 + 16 * i;
  header[e] = size; header[e + 1] = size;
  header.writeUInt16LE(1, e + 4); header.writeUInt16LE(32, e + 6);
  header.writeUInt32LE(images[i].length, e + 8); header.writeUInt32LE(offset, e + 12);
  offset += images[i].length;
});
await writeFile(join(root, 'favicon.ico'), Buffer.concat([header, ...images]));
const { unlink } = await import('node:fs/promises');
for (const size of sizes) await unlink(join(root, `icons/.fav-${size}.png`));
await browser.close();
console.log('brand assets generati');
