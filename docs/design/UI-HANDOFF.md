# UI handoff — chiusura controllata

## Sessione del 2 dicembre 2026 — riconciliazione e collaudo visivo

Stato di partenza verificato: `origin/dev` `cb3b652` contiene gia' X2 e X3 per intero (`feature/x2-payments`, `feature/x2-acquisition-fixes`, `feature/x3-review-catalog` e `feature/x3-proposals-review` risultano antenati di `dev`). Restava fuori il solo `feature/ui-redesign` `313a7e3`, 8 commit avanti e 40 indietro. Gli HEAD indicati nel prompt della sessione erano superati.

**Riconciliazione.** Worktree `bBasket-ui-integration`, branch `feature/ui-redesign-integ` creato da `origin/dev`, merge di `origin/feature/ui-redesign`. Conflitti solo in `receipt-detail.ts` e `receipt-detail.html`, risolti a mano tenendo la semantica funzionale piu' recente e la presentazione del ramo UI. L'auto-merge aveva inoltre prodotto una doppia dichiarazione di `paymentKinds`, rimossa. Nessuna modifica a `src/backend`, a `openapi/api-v1.json`, al client generato o a `deploy/`: il diff verso `dev` e' solo frontend, documentazione e tooling di smoke.

Conservati esplicitamente: contratto X3 di `receipt-resolution` (`curator`, `create`, `recompute`, `sendBundle`) al posto del `propose` obsoleto del ramo UI; sezioni «Anomalie risolte» ed «Evidenze dell'estrazione originale»; stato delle anomalie e link alla riga; dettaglio dei pagamenti stampati X2 con consegnato e resto, spostato nella scheda Pagamenti; campi scontrino completi (ragione sociale, partita IVA, indirizzo, ora, numero, valuta con guida) con gli id usati dal deep link «Correggi dato»; `confirmBlockers` nel pannello di verifica. Il contatore della scheda Anomalie conta solo anomalie aperte e warning attivi, cosi' le anomalie risolte non lo gonfiano.

**Ambiente di collaudo.** Stack isolato `bbasket-ui-b6b7a678860a` su `https://localhost:58713`, avviato con `Start-UiStack.ps1 -Port 58713 -ApiBaseImage ghcr.io/babbubba/bbasket-api:0.1.0-preview.743eaf5 -BuiltFrontendPath src/frontend/dist/bbasket/browser`. L'immagine API e' stata scelta dopo aver verificato che fra `743eaf5` e `cb3b652` non cambiano `src/backend`, OpenAPI, client generato e `deploy/`. AI fake, fixture sintetiche, due account con capability distinte. Nessun contatto con `bbasket-personal`, con gli stack delle altre sessioni o con Sparky. Stato in `%LOCALAPPDATA%\bBasket\private\ui-redesign\stacks\481b40dbd2aa\stack.json`.

**Esiti.** `npm run lint`, `npm run typecheck`, `npm run api:check`, `npm run build`: exit 0. `seed-ui-data.mjs`: exit 0. `capture-ui-shots.mjs`: prima esecuzione 130/140 con exit 1, dopo le correzioni 140/140 con exit 0. Nessuna eccedenza orizzontale in nessuna delle 140 catture (1440×900, 1920×1080, 768×1024, 390×844, 375×812, chiaro e scuro). Screenshot sintetici in `…\481b40dbd2aa\bbasket-ui-b6b7a678860a\shots\2026-12-02T02-34-17-926Z`.

**Difetti osservati nel browser e corretti**, elencati in [UI-TASKBOARD](UI-TASKBOARD.md). In sintesi: titolo in Georgia serif fino a 65 px contro la regola «H1 28px, niente serif» del design system; schede della revisione tagliate a meta' parola sotto i 576 px; azioni del footer di larghezze diverse su mobile; pagina Prezzi osservati di fatto inutilizzabile perche' la ricerca restituiva due famiglie con etichetta identica, nessuna selezione automatica scattava e «Mostra prezzi» restava disabilitato senza spiegazione. Il contrasto delle schede attive introdotto da X3 e' stato ricalcolato sull'albero integrato: 6,4:1 in chiaro e 8,4:1 in scuro, entro AA.

**Limiti residui.** La disambiguazione del mercato ricade sul prefisso dell'id quando due famiglie condividono nome, base di confronto e stato: con i soli campi esposti dall'API non c'e' altro da mostrare, e un'etichetta migliore richiederebbe un dato in piu' dal backend. Installazione PWA standalone, avvio da launcher e verifica su dispositivo Android non eseguiti. Monogramma non ispezionato alle taglie 16/24/32 px. Smoke di salvataggio, conferma, rettifica e annullamento non rieseguito in questa sessione: le catture coprono navigazione, revisione, catalogo e autorizzazioni, non il ciclo completo di mutazione.

**Integrazione pubblicata.** Commit di merge `2229267` con due genitori (`cb3b652` e `313a7e3`). `origin/dev` verificato immutato subito prima del push e portato in fast-forward da `cb3b652` a `2229267`. Pubblicato anche il ramo `feature/ui-redesign-integ`. Nessun force push, `main` non toccato.

**Demo personale aggiornata.** La versione realmente installata era `0.1.0-preview.743eaf5` per web e API, non la `0.1.0-preview.3f72c36` riportata nell'handoff precedente. Verificato che fra `743eaf5` e `2229267` non cambiano `src/backend`, `openapi/api-v1.json`, il client generato, `deploy/` e il Dockerfile del web: il contratto API e' identico, quindi e' stata sostituita la sola immagine frontend.

Immagine `ghcr.io/babbubba/bbasket-web:0.1.0-preview.2229267` costruita dalla seconda fase di `deploy/local/Web.Dockerfile` (stesso nginx e stesso `deploy/local/nginx.conf`) sul bundle compilato sull'host dal commit `2229267`, con `npm run api:check` e `npm run build` a exit 0. Applicata con un override Compose esterno contenente solo `services.web.image` e `up -d --no-deps --force-recreate --pull never --wait web`: nessuna migrazione eseguita, `postgres` e `api` non ricreati, nessun volume, account, scontrino o segreto toccato.

Verifiche dopo il riavvio: `web` healthy sull'immagine nuova, `api` ancora su `743eaf5`, `/api/v1/ready` risponde `{"status":"ready"}`, `/`, `/accedi`, `/mercato`, `/ngsw.json` e `/manifest.webmanifest` rispondono 200 (il 200 su `/mercato` conferma la fallback shell per le route client), `/api/v1/receipts` senza sessione risponde 401. Login e navigazione autenticata non provati da questa sessione: nessuna credenziale dell'utente e' disponibile qui.

**Rollback del solo web.** `bbasket.env` e `installed-version` sono rimasti a `0.1.0-preview.743eaf5` di proposito, perche' `BBASKET_VERSION` governa sia web sia API e non esiste un'immagine API con il nuovo tag. Basta quindi rieseguire il comando senza override per tornare all'immagine precedente, che resta locale:

```powershell
$p = "$env:LOCALAPPDATA\bBasket\personal"
docker compose --project-name bbasket-personal --env-file "$p\bbasket.env" -f <repo>/deploy/release/compose.yaml up -d --no-deps --force-recreate --pull never --wait web
```

Per riapplicare il redesign, ricreare un file fuori dal repository con sole tre righe e aggiungerlo come secondo `-f`:

```yaml
services:
  web:
    image: ghcr.io/babbubba/bbasket-web:0.1.0-preview.2229267
```

**Limiti dell'aggiornamento.** L'override e' esterno al progetto installato: un `up` eseguito senza di esso riporta il web a `743eaf5`. Per rendere persistente il redesign serve una preview completa con immagine API dello stesso tag, fuori dalla portata di questa sessione.

---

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
