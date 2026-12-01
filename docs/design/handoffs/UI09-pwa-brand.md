# Handoff UI09-pwa-brand / UI09 / audit PWA e brand

- Timestamp UTC: 2026-12-01 19:11 UTC
- Parent/task packet: UI09 audit dal coordinatore `/root`; ID non fornito.
- Handoff destination: `docs/design/handoffs/UI09-pwa-brand.md` in `C:/source/repos/babbubba/bBasket-ui-b`.
- Ownership: `src/frontend/public/manifest.webmanifest`, `src/frontend/src/index.html`, `src/frontend/ngsw-config.json` e questo handoff; rilasciata.
- Role/model/effort: subagente; model/effort Unknown. Nessuna escalation/delega; usage metrics NOT AVAILABLE.
- Branch/worktree: `feature/ui-redesign-wb`, `C:/source/repos/babbubba/bBasket-ui-b`; start HEAD `39af6bc8281d7ea90db0a847d82642321652b024`; applicazione e handoff commit `0e1a319ee13945d12ec12a319babcf61743d0c38`.
- Stato proposto: REVIEW. Controllo statico PASS, build/browser/device NOT RUN come richiesto.
- Documenti consultati: AGENTS Baseline 3.4, INDEX, TASKBOARD, LATEST, handoff template, redesign §7, UI02-wb, UI02-brand-ripresa e T03 evidence.

## Scope e risultato

- Manifest: `start_url`/`scope` `/`, `display: standalone`, quattro icone PNG any/maskable valide, tutte le destinazioni esistenti. Index punta a manifest, favicon SVG/ICO e Apple touch icon; Angular copia `public/**`.
- Cache: gruppo unico `public-shell` in prefetch; include index, manifest, icone, favicon, SVG brand, font Inter WOFF2 e bundle statici. Nessun `dataGroups` o pattern API/scontrini. La whitelist di navigazione precedente copriva solo `/` e `/accedi`, lasciando senza fallback PWA le route SPA dirette (`/catalogo`, `/spesa`, `/admin/ai`, ecc.). Corretto a fallback generale SPA con esclusione file statici e `/api/**`.
- Viewport/safe area: meta viewport contiene `viewport-fit=cover`; shell CSS usa inset top/bottom/left/right.
- Android: SVG foreground/background/monochrome e raster 108/432 sono presenti e validi in `src/frontend/public/brand/android/`. Nessuna cartella Android, Gradle wrapper o build file è presente nel frontend o nello spike controllato; lo spike T03 ha solo shell Angular e `capacitor.config.ts`, senza progetto native. Le icone sono sorgenti, non integrazione Android.

## Modifiche

- Modificato solo `src/frontend/ngsw-config.json`: `navigationUrls` ora `/**`, con esclusioni `!/**/*.*`, `!/**/*__*`, `!/api/**` per la fallback SPA e la separazione delle richieste API/statiche.
- Handoff aggiunto; manifest, index, icone e sorgenti Android invariati.
- Commit SHA: `0e1a319ee13945d12ec12a319babcf61743d0c38` (`fix(pwa): serve shell for client routes`).

## Test ed evidenze

| Comando/controllo | Ambiente | Exit code | Esito |
|---|---|---:|---|
| PowerShell: parse manifest/ngsw, start/scope/display, icone esistenti e dimensioni, link index, cache pubblica/API esclusa, fallback, viewport/safe-area | Windows PowerShell | 0 | PASS |
| PowerShell: parsing 3 SVG Android; firme e IHDR delle 6 PNG Android | Windows PowerShell | 0 | PASS (108×108 e 432×432) |
| Verifica file Gradle/wrapper nel repository e nello spike | `rg --files` / `Test-Path` | 0 | PASS: assenti |
| `git diff --check` | worktree UI | 0 | PASS |
| Build Angular, validatore/browser manifest/service worker, installazione dispositivo | — | — | NOT RUN per incarico |

## Blocchi/rischi

- La build effettiva non è stata usata per validare i glob Angular; verificare in preview che un refresh/deep link delle route PWA carichi l’app shell e che `/api/**` resti escluso.
- Browser: controllare manifest/install prompt in contesto HTTPS, installazione e apertura standalone, favicon/icone, cache after reload/offline, assenza di API/private responses nella cache e layout con safe area su viewport mobile/tablet. Registrare esiti e dimensioni.
- Android: non esiste pipeline nativa nel checkout. Dopo che la pipeline verrà introdotta e sarà disponibile un dispositivo autorizzato, verificare adaptive foreground/background/monochrome, launcher mask, splash, status/navigation bars, safe area, orientamento, back e install/launch. T03 resta BLOCKED per device fisico secondo TASKBOARD.
- Nessun build, browser, Docker o ambiente esterno usato; nessun segreto o dato privato aggiunto.

## Ripresa

Eseguire più avanti il build production della web app e la preview HTTPS sullo stack UI isolato; ispezionare manifest/service worker/cache e deep link in browser. Prova dispositivo Android solo dopo consegna di una pipeline nativa e device USB autorizzato. Board/LATEST restano al coordinatore.
