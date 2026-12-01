# UI handoff — chiusura controllata

1 dicembre 2026. [Taskboard UI](UI-TASKBOARD.md). UI-G1 attende verifica visiva e accettazione del committente.

## Consegna e rami

- `feature/ui-redesign` contiene le schermate, l'editor presentazionale e la modifica della navigazione PWA. Ultimo commit funzionale/test `f09c85d`. I singoli [handoff](handoffs/) riportano commit, controlli e limiti.
- `dev` remoto `1d8bdc8` integra il candidato UI `39af6bc` sopra `9654343`. Inclusi shell, Inter OFL, palette, Panoramica, scontrini e acquisizione, spesa/prezzi, catalogo, nutrizione, proposte, curatela, accesso, impostazioni, amministrazione AI, brand e tooling sintetico. Confronto di indice con `9654343` senza modifiche a backend, OpenAPI/client generato, `receipt-detail`, `receipt-evidence` o `receipts.css`. `main` resta fuori dall'operazione.
- I file `receipt-detail.ts` e `receipt-detail.html` hanno modifiche indipendenti in X2, anche su `origin/feature/x2-payments`. L'editor UI con quadratura sticky, schede che mantengono i form e foto mobile è disponibile per riconciliazione sul ramo UI. La fallback PWA di `0e1a319` resta sul ramo UI in attesa di prova browser.
- Worktree residui `bBasket-ui` (ramo UI), `bBasket-ui-a` (`feature/ui-redesign-wa`, `e842664`), `bBasket-ui-b` (`feature/ui-redesign-wb`, `c00dddf`), `bBasket-ui-c` (`feature/ui-redesign-wc`, `7c4fc46`) e `bBasket-ui-integration` (detached, `1d8bdc8`). Le patch dei worker sono integrate. Il worktree di integrazione usa una junction per le dipendenze frontend del solo worktree UI.

## Evidenze

- Candidato `dev` `1d8bdc8`, `npm run lint`, `npm run typecheck`, `npm run api:check`, `npm run build`, tutti exit 0. Bundle prodotto nel worktree di integrazione. Controllo whitespace del diff frontend e smoke, exit 0.
- Ramo UI `f09c85d`, `npm run lint`, `npm run typecheck`, `npm run api:check`, `npm run build`, tutti exit 0. Sintassi Node degli script smoke/cattura e diff dei contributi, exit 0. Audit asset SVG/PNG/ICO e controllo statico PWA passati. Mancano prova standalone e verifica Android. Il repo contiene asset Android e lo spike Capacitor, senza progetto nativo Gradle pronto.
- `Start-UiStack.ps1 -Port 58713 -ApiBaseImage ghcr.io/babbubba/bbasket-api:0.1.0-preview.449149b -BuiltFrontendPath src/frontend/dist/bbasket/browser`, exit 0. Bundle del checkpoint `d961300`, immagine API compatibile in modalità fake. HTTPS healthy e due account provisionati, con verifica Identity, workspace e accesso API. `Stop-UiStack.ps1`, exit 0, volumi sintetici conservati. RAM libera scesa a 69 MiB a stack attivo. Seed, smoke browser e screenshot non eseguiti. Nessun ambiente parser o personale coinvolto nel test.
- Modelli effettivi Sol 6.2 medium per implementazione/tooling e Luna 6 low per asset/smoke/audit. Massimo due worker attivi, nessuna build pesante in parallelo. Token, crediti e hit cache non esposti.

## Ambiente personale e rollback

`bbasket-personal` rimane configurato sulla preview `0.1.0-preview.0f16a02` per web e API. Al primo controllo web e PostgreSQL erano healthy e l'API in esecuzione. All'ultima lettura web, API e PostgreSQL risultavano `exited`. Questa sessione ha eseguito solo letture sull'ambiente personale. Riferimento web `ghcr.io/babbubba/bbasket-web:0.1.0-preview.0f16a02`, ID `sha256:0ca3733836bafa2e2a27bb54e20376ce0cb5480aa2975a09beb73485299d3ce6`. L'aggiornamento web è rinviato per memoria, assenza di smoke e stato dello stack da chiarire prima dell'avvio.

Per la prossima preview, verificare il candidato con smoke su stack isolato e confrontare OpenAPI con il commit dell'API in esecuzione. Compilare il web da `dev` verificato. Conservare l'immagine precedente per ID e usare un nuovo tag web legato allo SHA. Preparare un file Compose locale con sola `services.web.image` e quel tag, verificare la configurazione risolta e usare il progetto ed env esistenti di `deploy/release/compose.yaml`. Con l'override, eseguire `docker compose … up -d --no-deps --force-recreate --pull never --wait web`. Controllare servizio healthy, `/api/v1/ready`, login e navigazione senza esporre credenziali, poi leggere i log applicativi essenziali. Per rollback ripetere lo stesso comando con Compose ed env originali e senza override, dopo aver verificato che risolvano l'immagine precedente. Il comando riguarda solo `web`; la procedura di aggiornamento completa esegue migrazioni e va riservata agli upgrade che le richiedono. [Procedura release](../../deploy/release/README.md).

## Ordine di ripresa

1. Verificare risorse e stato dei rami X2. Avviare un nuovo stack fake con i grant aggiornati per lo smoke di rettifica, oppure aggiornare l'account sintetico A dello stack conservato. Passare bundle aggiornato con `-BuiltFrontendPath`. Eseguire seed e Chrome di sistema con pin SPKI, poi smoke e catture a 1440×900, 1920×1080, 768×1024, 390×844, 375×812 in chiaro e scuro. Confrontare con mockup, includendo le piccole taglie del monogramma, e archiviare screenshot sintetici. [Comandi stack](../../tests/smoke/ui/README.md).
2. Riconciliare la sola presentazione dell'editor con il ramo X2 stabilizzato in un worktree dedicato. Conservare evidenze, campi stampati, pagamenti, contratti, polling e ledger X2. Ripetere build e smoke su salvataggio, conferma, rettifica, isolamento, annullamento e geometria. Verificare fallback PWA e dispositivo Android quando disponibili.
3. Integrare gli ultimi contributi verificati in `dev` con l'autorizzazione applicabile. Valutare la preview `bbasket-personal` con la procedura sopra. UI-G1 richiede accettazione visiva del committente.
