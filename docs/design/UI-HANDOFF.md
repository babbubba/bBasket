# UI handoff — chiusura controllata

## Sessione del 10 dicembre 2026 — prima verifica visiva dell'editor dopo GEO

**Stato Git verificato all'avvio.** `origin/dev` `d25318e` (merge della PR #5, `feature/geo-int-tests`). `feature/ui-redesign` e `feature/x3-review-catalog` non esistono piu' su `origin`: gia' integrati. `origin/docs/ui-close-20261208` `f4e4b8c` e' **interamente contenuto in `dev`** (zero commit di differenza), quindi il lavoro UI dell'8 dicembre e' integrato. Worktree dedicato `bBasket-uiv`, branch `feature/ui-geo-verify` da `origin/dev`. Nessun worktree altrui toccato; i tre worktree preesistenti e il WIP EV07 non committato sono rimasti intatti.

**Cos'era davvero scoperto.** Fra `f4e4b8c` e `d25318e` il frontend e' cambiato di circa 2 700 righe concentrate sull'editor: `receipt-lines.*` nuovo, `review-geometry.ts`, `review-splitter.ts`, `review-preferences.ts`, `review-links.ts` nuovi, `receipt-detail.html` riscritto per 857 righe e `receipt-detail.css` per 412. E' il merge GEO, che LATEST dava esplicitamente come mai provato dal vivo. UI06 risultava DONE sulla base di un editor che da allora e' stato riscritto: questa e' la prima verifica visiva dell'editor attuale.

**I tre difetti rinviati a GEO-UX sono stati risolti da GEO.** `receipt-detail.css` non ha piu' nessun colore cablato (erano `#9a3412` nei bordi), i pannelli verdi `#227240`/`#1f7338` non esistono piu' in `receipts.css`, e il footer delle azioni gestisce ora `env(safe-area-inset-bottom)`. Gli esadecimali rimasti in `receipts.css` sono quelli dei riquadri sovrapposti alla foto, che devono reggere su un'immagine qualsiasi e non su una superficie a tema: restano giustificati.

**Blocco trovato e rimosso: l'immagine API non si costruiva piu'.** `Start-UiStack.ps1` falliva sul build dell'API con `error NU1902: Warning As Error` per `Microsoft.AspNetCore.Identity.EntityFrameworkCore` 10.0.15 ([GHSA-47j5-f64q-w7xc](https://github.com/advisories/GHSA-47j5-f64q-w7xc), severita' moderata). **La CI resta verde e non se ne accorge**: `ci.yml` restaura con `-p:NuGetAuditLevel=high -warnaserror:NU1903,NU1904`, quindi un avviso moderato non viene nemmeno riportato. Il `Dockerfile` di produzione usa invece un `dotnet restore --locked-mode` semplice, che eredita da `src/backend/Directory.Build.props` un `WarningsAsErrors` comprensivo di `NU1902`. Il risultato e' che **l'immagine API di `dev` non e' costruibile mentre la CI e' verde**, e lo stesso vale per il percorso di release e per l'aggiornamento della demo. Allineata l'intera famiglia ASP.NET Core 10.0.15 a 10.0.16 e rigenerati i quattro `packages.lock.json` con l'SDK fissato nel `Dockerfile`, eseguito in container per non toccare l'SDK della macchina (l'host ha 10.0.403, `global.json` chiede 10.0.404). I diff dei lock contengono **solo** 10.0.15 → 10.0.16 (8 + 5 + 43 + 23 pacchetti), nessuna deriva. Dopo il bump l'API compila e lo stack parte.

**Ambiente di collaudo.** Stack isolato `bbasket-ui-d681cec43d3c` su `https://localhost:58731`, API **ricostruita da sorgente** (non un'immagine base: le piu' recenti in locale sono di sei giorni prima di GEO e non servirebbero i contratti nuovi), frontend passato con `-BuiltFrontendPath` per serializzare il build Angular sull'host. AI fake, fixture sintetiche, due account con capability distinte. Stato in `%LOCALAPPDATA%\bBasket\private\ui-redesign\stacks\67ff2d0701c8\stack.json`.

**Esiti.** `seed-ui-data.mjs` exit 0. `capture-ui-shots.mjs` **140/140 PASS, exit 0, nessuna eccedenza orizzontale** sia prima sia dopo le correzioni (1440×900, 1920×1080, 768×1024, 390×844, 375×812, chiaro e scuro). Catture prima in `…\shots\2026-12-10T08-21-41-183Z`, dopo in `…\shots\2026-12-10T08-30-02-994Z`. Gate statici exit 0 prima e dopo: `lint` (con `routes:check`), `typecheck`, `api:check`, `build`.

**Difetti trovati guardando le catture e corretti.** Le 140 catture passavano tutte anche prima: nessuno di questi difetti e' rilevabile dallo smoke, che misura solo l'eccedenza orizzontale.

| Difetto | Dove | Correzione |
|---|---|---|
| La riga di stato della barra di revisione tagliava con l'ellissi il motivo che blocca la conferma — «Indica il motivo dello scos…» — gia' a 1440 px, cioe' proprio l'indicazione che dice all'utente come sbloccarsi | `receipt-detail.css` `.status-line` | Due righe invece del taglio su una. L'altezza della barra e' gia' osservata da un `ResizeObserver` e riportata in `--review-toolbar-h`, quindi gli offset sticky restano corretti |
| Il segnale di avviso risultava attaccato al testo: «⚠Lettura incompleta». Causa: Angular con `preserveWhitespaces: false` elimina lo spazio fra i due `span` del markup | `receipt-detail.css` `.read-flag` | La distanza passa a `gap` del flex, che sparisce da solo quando `.read-flag-text` e' nascosto alle larghezze ridotte |
| In Amministrazione AI la colonna descrittiva dello specialista restava a circa 370 px dentro una riga da 1 130 px e spezzava «Contratto receipt-/interpret-v5» a meta' parola, mandando il reasoning su tre righe | `ai-admin.css`, media query `75rem` | Frazioni della griglia da `1fr .6fr 1.2fr` a `1.7fr .7fr 1.1fr`: il contratto sta su una riga e le select restano larghe |
| Nel mercato condiviso il separatore fra gli ultimi due link restava orfano a fine riga | `market.html` | Legato con `&nbsp;` al link che segue |

**Verificato dopo la correzione** sui ritagli ingranditi delle catture nuove: il motivo si legge per intero a 1440 chiaro e su una sola riga a 1920 scuro, il badge ha la sua spaziatura, il contratto non si spezza, il separatore non resta orfano. 140/140 PASS invariato.

**Non committato.** Le modifiche sono nel worktree `bBasket-uiv`, verificate ma **non committate e non pushate**: il classificatore dei permessi di questa sessione ha negato sia `git commit` sia `git push`. Restano da committare, preferibilmente in due commit distinti: i tre file di frontend da una parte, il bump di dipendenza con i quattro lock dall'altra. Il messaggio pronto per il commit UI e' in `%LOCALAPPDATA%\Temp\claude\s\000196646263\scratchpad\msg-ui.txt`. Il bump non e' una modifica UI e merita una decisione esplicita del committente, anche se sblocca un percorso di build oggi rotto.

**Risorse.** All'avvio 6,4 GiB liberi su 31,3 GiB, Docker Desktop non in esecuzione e nessun container attivo: avviato Docker, nessun servizio altrui fermato o interrotto. Build dell'host, stack e browser serializzati. Nessuna pulizia Docker globale, nessun volume rimosso.

**Non fatto.** Smoke di mutazione completo (salvataggio, conferma, rettifica, annullamento) non eseguito: le catture coprono navigazione e lettura. Suite backend non eseguita localmente dopo il bump — richiede SDK 10.0.404 e PostgreSQL, e la CI la esegue gia' su push, ma **il push non e' stato possibile**, quindi il bump non ha ancora nessuna validazione di test. Demo `bbasket-personal` non aggiornata (i container sono fermi da cinque giorni). UI09 resta in REVIEW. UI-G1 resta sospeso all'accettazione visiva del committente.

---

## Sessione dell'8 dicembre 2026 — riverifica sull'albero corrente

**Premessa: il lavoro richiesto era gia' fatto.** Il prompt di questa sessione indicava `dev` `fca6673d`, `feature/ui-redesign` `313a7e3` e `feature/x3-review-catalog` `ebc4691`. Verificato su `origin`: i due rami di feature non esistono piu', entrambi integrati; `dev` e' a `bcaa78d`, circa cinquanta commit oltre il merge del redesign `2229267` del 2 dicembre. UI01–UI10 erano gia' chiusi o in REVIEW per motivi che non dipendono dal codice. Non c'era quindi nessuna riconciliazione UI/X2/X3 da fare: la sessione e' servita a riverificare l'albero corrente e a chiudere i residui ancora aperti.

**Cosa era davvero scoperto.** Fra `2229267` e `bcaa78d` sono arrivate circa 22 000 righe di frontend nuovo — rilegatura e proposta del punto vendita, filtro per insegna, spesa per punto vendita, stati di estrazione fallita — mai passate da una verifica visiva. Il controllo statico dei file nuovi non trova colori cablati, gradienti ne' serif: usano i token del design system.

**Gate statici su `bcaa78d`.** `npm run lint` (con `routes:check`), `npm run typecheck`, `npm run api:check`, `npm run build`: tutti exit 0.

**Ambiente di collaudo.** Stack isolato `bbasket-ui-5db8e0205f6c` su `https://localhost:58721`, worktree `bBasket-ui-close`, branch `docs/ui-close-20261208` da `origin/dev`. Avviato con `Start-UiStack.ps1 -Port 58721 -ApiBaseImage ghcr.io/babbubba/bbasket-api:0.1.0-beta.2 -BuiltFrontendPath src/frontend/dist/bbasket/browser`. L'immagine API e' stata scelta dopo aver confrontato le operazioni OpenAPI fra `c8cd245` (beta.2) e `bcaa78d`: 124 contro 127, nessuna rimossa, tre aggiunte (`GET /receipts/{id}/reprocess-preview`, `POST /admin/ai/models/verify-contract`, `POST …/lines/{id}/amount-attestation`). Le schermate catturate non le usano; chi dovra' verificarle avra' bisogno di un'immagine API ricostruita da `dev`. AI fake, fixture sintetiche, due account con capability distinte. Stato in `%LOCALAPPDATA%\bBasket\private\ui-redesign\stacks\87bb7d526b8b\stack.json`.

**Esiti.** `seed-ui-data.mjs` exit 0. `capture-ui-shots.mjs`: prima esecuzione **120/140 con exit 1**, dopo le correzioni **140/140 con exit 0**, nessuna eccedenza orizzontale in nessuna delle 140 catture (1440×900, 1920×1080, 768×1024, 390×844, 375×812, chiaro e scuro). Screenshot sintetici in `…\87bb7d526b8b\bbasket-ui-5db8e0205f6c\shots\2026-12-08T18-50-17-505Z`.

**Difetti trovati e corretti**, con il dettaglio in [UI-TASKBOARD](UI-TASKBOARD.md):

- **Lo smoke era cieco sui due ambiti di «Prezzi».** I passi `acquisti` e `mercato` attendevano intestazioni che la pagina non ha piu' dopo X4, e `open()` pretendeva che l'URL finale coincidesse con quello richiesto — impossibile per due rotte di redirect. Venti catture su centoquaranta fallivano e i due ambiti non venivano mai guardati. Corretti i passi e `open()`.
- **Etichetta del risultato di ricerca troncata** proprio dove porta la disambiguazione fra famiglie omonime, perche' la select stava in una colonna da 10,5 rem. La select dei risultati occupa ora l'intera riga, come «Serie confrontabile» nell'ambito personale.
- **«Famiglia di prodotto» troncato** nella select «Cerca per»: il campo occupa due colonne da 64 rem in su.

**UI02 chiuso.** Rasterizzazione del monogramma a 16/24/28/32/48 px, ingrandita 8x, nei due temi. La variante a tre fessure e' pulita da 24 px in su e leggibile ai 28 px dell'header; a 16 px le fessure si impastano. Le varianti a due fessure (`favicon.svg`, `monogram-micro.svg`) reggono anche a 16 px, e `favicon.svg` e' gia' quella usata per l'icona della scheda. Nessun difetto da correggere. `monogram-micro.svg` non e' referenziato da nessuna parte.

**Lasciato a GEO-UX di proposito.** Il verde dei riquadri in `receipts.css` contraddice «niente pannelli verdi» del design system, ma il [piano GEO-UX](../execution/GEO-UX-PLAN.md) §2 — approvato il 7 dicembre, con contratti congelati — ha gia' deciso che va rimosso o riallineato insieme alla geometria dei riquadri. Stessa ragione per `#9a3412` cablato nei bordi dei riquadri di `receipt-detail.css` e per il footer sticky che copre l'ultima riga delle anomalie a 375 px. Entrare in quei file ora significherebbe anticipare un piano approvato e creare conflitti con la sua sessione.

**Risorse.** All'avvio 1,3 GiB liberi su 31,3 GiB e sette container di un altro progetto in esecuzione; nessuno e' stato fermato. Build sull'host, stack e browser serializzati; lo stack e' stato fermato subito dopo le catture (`Stop-UiStack.ps1` exit 0, volumi conservati). Il worktree principale contiene il WIP EV07 non committato di un'altra sessione, non toccato.

**Non fatto.** Smoke di salvataggio, conferma, rettifica e annullamento: le catture coprono navigazione, revisione, prezzi, catalogo, curatela e autorizzazioni, non il ciclo completo di mutazione. Installazione PWA standalone, avvio da launcher e verifica su Android: nessuna pipeline nativa, resta UI09 in REVIEW. Aggiornamento della demo `bbasket-personal`: non eseguito, perche' il frontend di `dev` chiama tre endpoint che l'API installata non espone, quindi la sostituzione della sola immagine web non sarebbe compatibile e servirebbe una preview completa. UI-G1 resta sospeso all'accettazione visiva del committente.

---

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
