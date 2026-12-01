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

**Stato installato (verificato il 1 dicembre 2026, sessione di aggiornamento del web).** `bbasket-personal` esegue la preview `0.1.0-preview.3f72c36` per web e API: `dev` `3f72c36` contiene il redesign UI `1d8bdc8` e la correzione pagamenti X2. Accesso: `https://192.168.1.11:8543`, certificato della CA privata `%LOCALAPPDATA%\bBasket\personal\tls-root.pem`. Servizi `web` e `postgres` healthy, `api` in esecuzione, `/api/v1/ready` 200, `/accedi`, `/`, `ngsw.json` e il manifest rispondono 200, `/api/v1/receipts` senza sessione risponde 401. Nessun errore applicativo nei log tranne un rifiuto antiforgery per un cookie emesso con il key ring precedente: disconnettersi o cancellare i cookie del sito e rifare il login. Navigazione autenticata e login non provati da questa sessione: nessun account e il browser integrato non si fida della CA privata.

**Cronologia della sessione.** Compatibilità: tra `0f16a02` (preview installata all'inizio) e `1d8bdc8` nessuna differenza in `src/backend`, OpenAPI, client generato, `deploy/` e Dockerfile API; tra `1d8bdc8` e `3f72c36` il frontend cambia solo `receipt-detail.ts` e OpenAPI è invariato. L'aggiornamento del solo web era quindi compatibile. Con RAM disponibile circa 750 MiB la compilazione Node è stata evitata: immagine `ghcr.io/babbubba/bbasket-web:0.1.0-preview.1d8bdc8` (ID `sha256:b23904533c518f9e64af591c068316caca8f02c19cd5e2dfd27fff6532c7a890`) costruita con `tests/smoke/ui/PrebuiltWeb.Dockerfile` dal bundle `dist` del worktree di integrazione (prodotto alle 20:15:15, nessun sorgente modificato dopo, worktree pulito a `1d8bdc8`). Avviati i container esistenti `postgres` e `api` senza ricrearli (Compose ha rieseguito `migrate` alla stessa versione, nessuna migrazione da applicare) e ricreato il solo `web` con un override Compose contenente solo `services.web.image`, `--no-deps --force-recreate --pull never --wait`. Il web è risultato healthy.

**Interferenza con un'altra sessione.** Pochi minuti dopo, la sessione X2 ha reinstallato da zero `bbasket-personal` a `0.1.0-preview.3f72c36` (autorizzazione dell'utente in quella sessione, come riportato in `docs/handoffs/LATEST.md` di `dev`): `bbasket.env` e `installed-version` aggiornati alle 20:40, volumi `bbasket-personal_{postgres,receipt-storage,data-protection}` ricreati alle 19:40 UTC, quindi database, scontrini e account precedenti non esistono più e serve un nuovo account (`New-BBasketAccount.ps1`) e la scelta dei modelli nel pannello admin AI. Segreti, certificati TLS e profilo Sparky sono stati conservati. Questa sessione non ha cancellato né modificato volumi, ma l'avvio dello stack precedente e la reinstallazione si sono sovrapposti. L'override del web `1d8bdc8` è stato superato e il file temporaneo rimosso. L'immagine `…:0.1.0-preview.1d8bdc8` resta locale e inutilizzata.

**Immagini locali conservate per rollback.** Web `0.1.0-preview.0f16a02` (`sha256:0ca3733836bafa2e2a27bb54e20376ce0cb5480aa2975a09beb73485299d3ce6`, grafica precedente), web `0.1.0-preview.1d8bdc8` (redesign senza la modifica a `receipt-detail.ts`), API `0.1.0-preview.0f16a02` e `0.1.0-preview.449149b`.

**Rollback del solo web.** Il contratto API è identico da `0f16a02` a `3f72c36`, quindi qualunque delle due immagini web precedenti è compatibile con l'API installata. Creare un file fuori dal repository con solo:

```yaml
services:
  web:
    image: ghcr.io/babbubba/bbasket-web:0.1.0-preview.0f16a02
```

e dal progetto esistente eseguire, con `$p = "$env:LOCALAPPDATA\bBasket\personal"`:

```powershell
docker compose --project-name bbasket-personal --env-file "$p\bbasket.env" -f <repo>/deploy/release/compose.yaml -f <override.yaml> up -d --no-deps --force-recreate --pull never --wait web
```

Controllare `docker ps` (immagine e stato healthy) e `/api/v1/ready`. Per tornare al web installato rieseguire il comando senza override: `bbasket.env` risolve `0.1.0-preview.3f72c36`. Database, volumi, API e segreti non vengono toccati. Un rollback completo, con API e database, richiede `Update-BBasket.ps1` o `Restore-BBasket.ps1` con un backup valido ed è fuori dalla portata di questa procedura; non esiste un backup precedente alla reinstallazione.

Per la prossima preview, verificare il candidato con smoke su stack isolato e confrontare OpenAPI con il commit dell'API in esecuzione. Compilare il web da `dev` verificato. Conservare l'immagine precedente per ID e usare un nuovo tag web legato allo SHA. Preparare un file Compose locale con sola `services.web.image` e quel tag, verificare la configurazione risolta e usare il progetto ed env esistenti di `deploy/release/compose.yaml`. Con l'override, eseguire `docker compose … up -d --no-deps --force-recreate --pull never --wait web`. Controllare servizio healthy, `/api/v1/ready`, login e navigazione senza esporre credenziali, poi leggere i log applicativi essenziali. Per rollback ripetere lo stesso comando con Compose ed env originali e senza override, dopo aver verificato che risolvano l'immagine precedente. Il comando riguarda solo `web`; la procedura di aggiornamento completa esegue migrazioni e va riservata agli upgrade che le richiedono. [Procedura release](../../deploy/release/README.md).

## Ordine di ripresa

1. Verificare risorse e stato dei rami X2. Avviare un nuovo stack fake con i grant aggiornati per lo smoke di rettifica, oppure aggiornare l'account sintetico A dello stack conservato. Passare bundle aggiornato con `-BuiltFrontendPath`. Eseguire seed e Chrome di sistema con pin SPKI, poi smoke e catture a 1440×900, 1920×1080, 768×1024, 390×844, 375×812 in chiaro e scuro. Confrontare con mockup, includendo le piccole taglie del monogramma, e archiviare screenshot sintetici. [Comandi stack](../../tests/smoke/ui/README.md).
2. Riconciliare la sola presentazione dell'editor con il ramo X2 stabilizzato in un worktree dedicato. Conservare evidenze, campi stampati, pagamenti, contratti, polling e ledger X2. Ripetere build e smoke su salvataggio, conferma, rettifica, isolamento, annullamento e geometria. Verificare fallback PWA e dispositivo Android quando disponibili.
3. Integrare gli ultimi contributi verificati in `dev` con l'autorizzazione applicabile. Valutare la preview `bbasket-personal` con la procedura sopra. UI-G1 richiede accettazione visiva del committente.
