# UI handoff — checkpoint fine Fase A (parziale)

**Sessione interrotta su richiesta dell'utente dopo la Fase A; il redesign NON è completo. UI-G1 PENDING.**

## Stato repository
- Ramo `feature/ui-redesign` (worktree `C:\source\repos\babbubba\bBasket-ui`), base `dev` 02ac785 + docs UI. Contiene il merge di W-A (`00afb9f`) e W-C (`f1349b9`). Pushato solo questo ramo.
- Branch di lavoro locali (non pushati): `feature/ui-redesign-wa`, `-wb`, `-wc`; worktree `../bBasket-ui-a`, `-b`, `-c`. Eliminabili solo dopo l'integrazione.
- Verifica albero integrato (prima del lavoro W-B): `npm run lint` exit 0, `npm run typecheck` exit 0, `npm run build` exit 0. `api:check` e smoke browser NON eseguiti.

## Fatto
- UI01/UI04 parziale: `src/frontend/src/styles.css` riscritto (token light/dark mappati su variabili Ionic, alias legacy `--ground/--panel/--ink/--muted/--line/--accent/--accent-ink/--error`, scala tipografica, focus ring, reduced-motion, `.num`, primitive `.btn/.field/.badge/.card/.toolbar/.table`); `theme.ts` e `index.html` con nuovo theme-color. Dettagli: `handoffs/UI01-04-wa.md`.
- UI-STACK parziale: script stack isolato AI fake in `tests/smoke/ui/` (porta prevista 58713, subnet 172.30.87.0/24, proxy .10, tag `bbasket-ui-api:base`, capability curatore/admin nel JSON di `--provision-account`). Non eseguiti: nessun exit code. Nessun container/immagine/rete/volume creato. Dettagli: `handoffs/UI-stack-wc.md`.
- UI02: W-B stava rifinendo monogramma, favicon, icone PNG e `scripts/build-brand-assets.mjs` nel worktree `bBasket-ui-b` (file modificati/non tracciati, vedi sotto).

## Non fatto
UI03 shell e navigazione; componenti `src/app/shared/ui/`; `docs/design/UI-CONVENTIONS.md`; Inter self-host; verifica contrasti; UI05–UI10; seed e script screenshot; screenshot di qualsiasi tipo; smoke browser esistente (`tests/smoke/receipt-browser.mjs`, che dipende da etichette da preservare: heading «I miei scontrini»/«Accedi», bottone «Esci», select «Tema», `ion-content`).

## Prossimi passi
1. Verificare W-B: `git -C ../bBasket-ui-b status` / `log`; committare e integrare se coerente (nessun trailer Co-authored-by, utente `babbubba`).
2. Eseguire e correggere `Start-UiStack.ps1` (verificare che l'API base includa le route T26–T32), poi scrivere seed e script screenshot.
3. UI03 shell + `shared/ui` + `UI-CONVENTIONS.md`, poi Fase B (UI05/06, UI07, UI08) con max 3 worker e ownership disgiunta, UI09/UI10.
4. Integrazione in `dev` solo dopo conclusione del parser e autorizzazione esplicita.

## Vincoli rispettati
Nessuna modifica a parser, backend, contratti API, benchmark; nessun container/servizio altrui toccato; nessuna chiamata a Sparky; nessun merge in dev/main, force push, tag o release.
