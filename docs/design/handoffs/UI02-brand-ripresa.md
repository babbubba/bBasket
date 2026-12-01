# Handoff UI02-brand-ripresa / UI02 / asset brand

- Timestamp UTC: 2026-12-01 18:55 UTC
- Parent session ID / task packet path: task ricevuto dal coordinatore `/root`; ID non disponibile.
- Handoff file destination and transfer to coordinator (source + canonical path): `docs/design/handoffs/UI02-brand-ripresa.md` nel worktree `C:/source/repos/babbubba/bBasket-ui-b`.
- Active lock paths / claimed UTC: ownership assegnata dal coordinatore a `src/frontend/public/brand/`, `src/frontend/public/icons/`, favicon e `scripts/build-brand-assets.mjs`; nessun lock condiviso attivo. Tavola assegnata `docs/design/brand/brand-verification.svg`.
- Autore/role (coordinator/subagent): subagente asset UI02.
- Requested / actual model ID and effort, profile, routing reason: Unknown / Unknown; contesto a RAM limitata, task circoscritto alla verifica degli asset.
- Escalation (prior attempts, cause, next model) / delegation count: nessuna escalation, nessuna delega.
- Usage metrics: NOT AVAILABLE.
- Branch/worktree, start HEAD, end HEAD (or uncommitted diff): `feature/ui-redesign-wb`, `C:/source/repos/babbubba/bBasket-ui-b`; start `c3eb572197ad27e944c11a19542aa46f396cf0c3`; commit deliverable `9a64277d859e0e3dce2291ed2bcf65679eb3eeb2`.
- Assigned task, R IDs, gate, owner: UI02 brand assets; requisito UI-UX-REDESIGN §3; owner asset UI02.
- Stato proposto (DONE candidate / REVIEW / BLOCKED / INCOMPLETE): REVIEW; tavola e controlli statici completati, resta non verificata la rasterizzazione alla build.
- Handoff precedenti consultati: `docs/design/handoffs/UI02-wb.md`, `docs/design/UI-HANDOFF.md`, `docs/handoffs/LATEST.md`.
- Spec/ADR e versione consultate: AGENTS.md Baseline 3.4, `docs/INDEX.md`, `docs/execution/TASKBOARD.md`, `docs/design/UI-UX-REDESIGN-1.0.md` §3 e `docs/design/brand/`.

## Scope e risultato

Creato `docs/design/brand/brand-verification.svg`, una tavola autonoma con lockup light/dark e confronto dei campioni 16/24/32/48/192/512 px. Per i campioni piccoli la tavola usa la variante micro a due fessure; quelli SVG sono ingranditi per ispezione e non dichiarati pixel-perfect. Include anche i formati app e Android attesi, note di contrasto e taglie riscontrate.

Il logo approvato e gli asset runtime non sono stati modificati. La variante micro è già usata dal `favicon.svg`. La tavola è un riferimento statico: non è stata rasterizzata e non dimostra l’aspetto effettivo in browser o launcher.

| Criterio | Stato | Evidenza |
|---|---|---|
| Lockup light/dark e campioni 16/24/32/48/192/512 | PASS | `docs/design/brand/brand-verification.svg` |
| SVG runtime e tavola ben formati | PASS | parsing XML PowerShell: 11 SVG validi |
| PNG runtime valide e taglie previste | PASS | firme PNG e dimensioni IHDR verificate per tutte le 11 PNG |
| ICO con directory 16/32/48 valida | PASS | 3 entry e range dei payload entro file |
| Verifica visiva asset PNG | PARZIALE | vista `icon-512.png`; nessun render della tavola SVG né visione al pixel delle taglie piccole |
| Generazione asset, lint, typecheck, build e ngsw | NOT RUN | esclusi dal task e dal budget RAM |
| Pipeline Android reale | NOT RUN | lo spike T03 non costituisce pipeline Android e resta senza progetto Android/resources |

## Modifiche

- Aggiunta `docs/design/brand/brand-verification.svg`.
- Aggiunto questo handoff individuale.
- Nessuna modifica ad asset master/runtime, `scripts/build-brand-assets.mjs`, configurazione PWA o Android.
- Commit: `9a64277d859e0e3dce2291ed2bcf65679eb3eeb2` (`docs(ui): add brand verification plate`).

## Test ed evidenze

| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---:|---|---|
| Parsing XML SVG con PowerShell | Windows PowerShell 7 | 0 | PASS, 11 SVG | include tavola, favicon, asset brand e tre sorgenti Android |
| Verifica firma PNG e dimensioni IHDR | PowerShell 7 | 0 | PASS, 11 PNG | icone PWA 192/512, maskable 192/512, Apple 180, Android 108/432 |
| Verifica directory e offset ICO | PowerShell 7 | 0 | PASS | tre entry 16/32/48; payload entro i limiti del file |
| `git diff --check` | Git per Windows | 0 | PASS | nessun whitespace error |
| Ispezione immagine locale `icon-512.png` | tool immagine locale | — | PASS limitato | marchio centrato, contrasto arancione/antracite; nessun controllo di rendering Chromium |
| Build/rasterizzazione frontend e test applicativi | — | — | NOT RUN | non richiesti; Chrome/browser e build esclusi dal prompt per limite RAM |

## Blocchi/rischi

- Il rapporto noto di circa 2.7:1 tra #F97316 e #FAFAF9 resta sotto 3:1 se il monogramma è trattato come grafica essenziale; tavola e handoff indirizzano a usare wordmark scuro nel lockup light. Il master è stato preservato per non cambiare la direzione approvata.
- La tavola non sostituisce un render a pixel reali. Dopo che la RAM lo consente, eseguire lo script esistente per rigenerare gli asset solo se si modifica uno dei sorgenti e verificare favicon/manifest/ngsw con build e render reali.
- Android resta solo uno spike con file sorgente/raster; nessuna integrazione in progetto Android o prova su dispositivo.
- Ownership asset rilasciata al termine. Il coordinatore deve ricevere/integrare questo handoff dal worktree; board e `LATEST.md` restano di sua proprietà.

## Ripresa

Prossimo passo atomico: integrare o fare cherry-pick del commit di consegna nel ramo coordinato, verificare la tavola e aggiornare board/LATEST. Se si decide di completare la validazione asset quando la RAM consente, eseguire la build esistente in una sessione dedicata e registrare exit code; non ripetere i controlli statici già elencati.

Checklist: diff reviewed; test registrati; nessun segreto o foto privata; handoff persistito; coordinatore da notificare.
