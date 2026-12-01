# UI02-wb — Monogramma b: asset runtime (PARZIALE)

Branch `feature/ui-redesign-wb`. Sessione chiusa in anticipo su richiesta del coordinatore.

## Fatto
- SVG in `src/frontend/public/brand/`: `monogram`, `monogram-mono` (currentColor), `monogram-micro`, `logo-light`, `logo-dark` (wordmark **bBasket** disegnato come path monoline originali: nessun font, nessuna dipendenza da fallback), `app-icon`; `android/` foreground/background/monochrome SVG + PNG 108/432.
- `public/favicon.svg`, `favicon.ico` (16/32/48), `icons/icon-192|512.png`, `icon-maskable-192|512.png` (glifo ~62% centrale), `apple-touch-icon-180.png`.
- `scripts/build-brand-assets.mjs` (arg: percorso playwright-core/index.mjs o `PLAYWRIGHT_MODULE`; `BBASKET_CHROMIUM_PATH` per eseguibile). Playwright-core copiato in `%LOCALAPPDATA%\bBasket\private\ui-redesign\tools`.
- Aggiornati manifest (any + maskable separati, #FAFAF9), `index.html` (favicon svg/ico, apple-touch, theme-color), `ngsw-config.json` (`/brand/*.svg`, favicon).

## Comandi
- `node scripts/build-brand-assets.mjs ...` con Chrome di sistema: exit 0 (Chromium Playwright 1223 non eseguibile nel PC: usato `C:\Program Files\Google\Chrome`).
- NON eseguiti: `npm ci`, `npm run build` (dist/ngsw non verificati).

## Contrasti (calcolo WCAG manuale)
- #F97316 su #121212: ~6.7:1 OK. #171717 su #F97316: ~6.4:1 OK.
- #F97316 su #FAFAF9 (light): ~2.7:1, SOTTO 3:1 come elemento grafico. Mitigazione: wordmark scuro nel lockup; valutare tile antracite o arancione più scuro per il mark su fondo chiaro.

## Mancante / limiti
- Tavola `brand-verification.svg/.png` non prodotta; nessun controllo visivo a 16/24 px (solo icon-512 vista).
- Geometria da rifinire: nell'icona le fessure sono ravvicinate al bordo del cestino; wordmark e lockup non ispezionati visivamente.
- Android: spike `spikes/m0/t03/mobile/` ha solo `capacitor.config.ts` e app Angular, nessuna cartella `android/` né resources: icone non integrate (da fare in UI09: mipmap, adaptive XML, splash).
- PWA: cache ngsw da verificare dopo build.

## Prossima azione
Build + verifica ngsw, tavola di verifica, ritocco fessure, rendering micro 16/24 px.
