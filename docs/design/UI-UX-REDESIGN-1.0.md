# bBasket — UI/UX Redesign 1.0

**Data:** 1 dicembre 2026  
**Stato:** direzione grafica e monogramma approvati dal committente; piano operativo da eseguire.  
**Repository:** https://github.com/babbubba/bBasket  
**Base remota ispezionata:** `dev`, `02ac785f3b111b984baa73bafa406303839002c2`. Verificare nuovamente HEAD prima di iniziare.  
**Branch operativo:** `feature/ui-redesign` (già predisposto; non ricrearlo). Sessione parser in parallelo: [AGENT-EXECUTION.md](AGENT-EXECUTION.md) è vincolante e prevale sulle istruzioni di integrazione precedenti. Consultare [DESIGN-SYSTEM.md](DESIGN-SYSTEM.md) e i mockup collegati; aggiornare esclusivamente [UI-TASKBOARD.md](UI-TASKBOARD.md) e [UI-HANDOFF.md](UI-HANDOFF.md).

## 1. Mandato e perimetro

Trasformare bBasket in un prodotto consumer moderno per la gestione della spesa, con identità arancione, logo **Monogramma b**, interfaccia desktop e mobile coerente e review degli scontrini orientata alle anomalie. Implementare codice e asset effettivi: non limitarsi a scrivere documentazione o produrre mockup.

Il redesign riguarda frontend, navigazione, accessibilità, asset e relativi test. Conservare Angular standalone/Signals, Ionic, client API generato e logica applicativa esistente. Nessun nuovo framework grafico, backend, database, migrazione, modifica ai contratti, specialista AI o cambiamento del modello di autorizzazione. Non introdurre servizi CDN, font remoti o telemetria di terzi. Eventuali nuovi requisiti funzionali non realizzabili con le API esistenti sono fuori perimetro e vanno annotati, non simulati.

### Stato di partenza verificato in sola lettura

- `src/frontend/src/styles.css` definisce già token globali, palette Ionic, `.shell-width`, `.content`, `.panel`, `.button`, `.intro h1` in Georgia e spacing verticale ampio. Sono punti di intervento concreti, non una ragione per aggiungere un altro foglio di override.
- `src/frontend/src/app/app.html` contiene header, icona PNG, selettore tema e router outlet; le singole pagine contengono navigazione locale. Centralizzare il layout mantenendo URL e deep link.
- `src/frontend/src/app/receipts/receipt-detail.html` contiene già quadratura, anomalie, componenti evidence/resolution, slider del pannello immagine, stato processing e versioni. Rifattorizzare la presentazione, riusare i binding e preservare la semantica.
- Asset esistenti: `src/frontend/public/icons/icon-192.png`, `icon-512.png`, `src/frontend/public/manifest.webmanifest`. L'albero consultato mostra uno spike Capacitor in `spikes/m0/t03/mobile/`; non trattarlo come packaging Android definitivo senza verificarne lo stato effettivo.
- `docs/handoffs/LATEST.md` riporta G0a–G5 PASS, G6 PENDING, T33 REVIEW (problema batch resolver), T34 DONE, prova Android fisica ancora mancante e preparazione beta. Il redesign non risolve né scavalca questi vincoli. Non aggiornare i gate canonici senza evidenze.

Riferimenti al commit ispezionato:

- [Stili globali](https://github.com/babbubba/bBasket/blob/02ac785f3b111b984baa73bafa406303839002c2/src/frontend/src/styles.css)
- [Application shell](https://github.com/babbubba/bBasket/blob/02ac785f3b111b984baa73bafa406303839002c2/src/frontend/src/app/app.html)
- [Editor scontrino](https://github.com/babbubba/bBasket/blob/02ac785f3b111b984baa73bafa406303839002c2/src/frontend/src/app/receipts/receipt-detail.html)
- [Dipendenze frontend](https://github.com/babbubba/bBasket/blob/02ac785f3b111b984baa73bafa406303839002c2/src/frontend/package.json)
- [Handoff](https://github.com/babbubba/bBasket/blob/02ac785f3b111b984baa73bafa406303839002c2/docs/handoffs/LATEST.md)

## 2. Design system approvato

Stile: moderno, compatto, leggibile, neutro con accenti arancioni. Ispirazione: personal finance + grocery intelligence. Niente titoli serif, bordi doppi, card inutilmente alte, gradienti decorativi o superfici interamente arancioni.

### Token di riferimento

| Token semantico | Light | Dark |
|---|---|---|
| Brand (logo) | `#F97316` | `#F97316` |
| Primary/action | `#C2410C` | `#FB923C` |
| On primary | `#FFFFFF` | `#171717` |
| Primary hover | `#9A3412` | `#FDBA74` |
| Background | `#FAFAF9` | `#121212` |
| Surface | `#FFFFFF` | `#202020` |
| Surface subtle | `#F5F5F4` | `#262626` |
| Text | `#1C1917` | `#FAFAFA` |
| Text secondary | `#57534E` | `#A3A3A3` |
| Decorative border | `#E7E5E4` | `#353535` |
| Control border | `#78716C` | `#737373` |
| Selected background | `#FFEDD5` | `#39271C` |
| Selected text | `#9A3412` | `#FDBA74` |
| Success text / background | `#166534` / `#DCFCE7` | `#86EFAC` / `#1C3829` |
| Warning text / background | `#92400E` / `#FEF3C7` | `#FCD34D` / `#3D321C` |
| Error text / background | `#B91C1C` / `#FEE2E2` | `#FCA5A5` / `#422323` |
| Info text / background | `#1D4ED8` / `#DBEAFE` | `#93C5FD` / `#1E304C` |

I colori sono riferimenti implementativi; verificare combinazioni reali, stati disabled, focus, selected, placeholder e icone. WCAG 2.2 AA: testo normale almeno 4.5:1, testo grande 3:1, componenti/indicatori essenziali 3:1 ove applicabile. Non usare #F97316 come testo normale su bianco o come sfondo con testo bianco senza verifica. Colori di stato distinti dall'accento di brand; stato sempre espresso anche da testo/icona.

- Font: Inter (self-host WOFF2 con licenza OFL inclusa), fallback `system-ui, -apple-system, BlinkMacSystemFont, "Segoe UI", sans-serif`. Se indisponibile, usare il fallback senza bloccare il task. Nessun serif.
- H1 26–30 px desktop, 22–26 px mobile; H2 18–20 px; body 14–16 px; metadata 12–13 px. Numeri monetari tabulari, allineati a destra in tabella.
- Spacing 4/8/12/16/24/32 px; page padding desktop 24–32 px, mobile 16 px. Radius 8–12 px; badge/pill solo per stato.
- Input/button desktop 36–40 px, mobile touch target consigliato 44–48 px. Un solo livello di bordo per controllo. Primary, secondary, tertiary, danger; disabled leggibile, focus visibile, loading con testo.
- Riutilizzare Ionicons compatibili con le dipendenze presenti; se non dichiarati direttamente, verificare e dichiarare solo la dipendenza iconografica necessaria. Non mescolare famiglie di icone o usare emoji come UI.
- Centralizzare custom properties e variabili Ionic (`--ion-color-primary` e varianti, RGB, contrast, background/text ecc.); preservare i token esistenti come alias transitori se serve; eliminare colori legacy duplicati. Mantenere `system/light/dark`, persistenza e reazione al tema OS.

## 3. Logo — Monogramma b

### Brief vincolante

- Nome esatto: **bBasket** (b minuscola, B maiuscola), senza tagline obbligatoria.
- Simbolo: lettera b minuscola geometrica, asta verticale chiaramente riconoscibile, pancia inferiore che diventa il profilo di un cestino; pochi tagli verticali interni richiamano le fessure del cestino.
- Forme arrotondate, flat, silhouette autonoma; niente carrello generico, dettagli minuti, effetti 3D, ombre o gradienti.
- Colore di brand `#F97316`; mark pieno o tracciato con contrasto adeguato al supporto. Per icona app: fondo arancione e monogramma antracite, oppure soluzione inversa coerente.
- Wordmark sans-serif semibold/bold, nessun testo nell'icona quadrata. Restare leggibile a 16–24 px; semplificare le fessure nella variante micro se necessario.

### Deliverable richiesti

Creare un master SVG originale, deterministico ed editabile (path, viewBox, nessuna immagine embedded o font remoto). Varianti: simbolo a colori, monocromatico, lockup orizzontale chiaro/scuro, icona quadrata e favicon SVG/ICO se necessaria. Nomi indicativi: `public/brand/monogram.svg`, `logo-light.svg`, `logo-dark.svg`, `monogram-mono.svg`; usare directory esistenti dove opportuno. Verificare wordmark anche con font fallback. Generare PNG 192/512 per il manifest e asset maskable separato, con contenuto significativo nell'area sicura centrale. Aggiornare favicon, manifest, theme-color e riferimenti header/login. Verificare cache/service worker dopo il cambio asset.

Per Android: verificare pipeline Capacitor reale e, se presente, generare foreground/background adaptive icon, icone legacy/densità richieste, eventuale monochrome per icona tematica e splash coerente. Non creare un secondo frontend o trasformare lo spike in app definitiva senza necessità; se pipeline assente, consegnare asset sorgenti e annotare integrazione residua. Non dichiarare verificato il launcher fisico senza dispositivo.

Produrre una tavola SVG/PNG di confronto su light/dark e dimensioni 16/24/48/192 px. La direzione è approvata; la resa vettoriale definitiva resta da verificare visivamente, senza fermare il resto dell'implementazione per una scelta di dettaglio reversibile.

## 4. Application shell responsive

### Desktop (proposta da 1024 px)

Sidebar persistente 232–248 px, comprimibile a circa 64–72 px, brand in alto. Header contenuto 56–64 px con breadcrumb/titolo contestuale e menu utente (tema e logout). Main fluido con max-width solo dove opportuno, nessun padding verticale enorme. Un solo scroll principale, salvo editor split-view.

Navigazione personale: Panoramica, Scontrini, La mia spesa (incluso storico), Prezzi osservati, Nutrizione. Catalogo: Prodotti, Proposte. Curatela e Amministrazione AI: voci solo per grant effettivi e distinti; Impostazioni nel gruppo appropriato o menu utente. Non attribuire privilegi per semplice visibilità del menu. Mantenere route guard, server authorization, sessione e logout esistenti. Rimuovere link duplicati nelle pagine; breadcrumb/back solo per navigazione contestuale. Evidenziare route attiva, inclusi percorsi figli.

### Tablet e mobile

Sidebar drawer su tablet, bottom navigation su mobile (indicativamente sotto 768 px): Home, Scontrini, Scansiona, Prezzi, Altro. Altro contiene spesa, nutrizione, catalogo, proposte e amministrazione se autorizzata. Scansiona apre il flusso di acquisizione esistente, non una seconda implementazione della camera. Safe areas, tastiera virtuale, orientamento, Android back e browser back. Menu/overlay accessibili, chiusura ESC e focus ripristinato. Non sovrapporre bottom bar, sticky footer o contenuti.

Login con logo e design system, senza sidebar o bottom nav autenticata. Stati di sessione scaduta, forbidden, loading ed errore preservati.

## 5. Schermate e comportamento

### Panoramica e scontrini

- Panoramica: spesa del mese, numero di scontrini confermati, bozze da verificare, andamento, ultimi acquisti e azione acquisizione in evidenza. Riutilizzare API e dati esistenti; esplicitare periodo e valuta. Le bozze non concorrono alla spesa confermata. Se un KPI non è disponibile con API esistenti, ometterlo e documentare il limite. Non mostrare dati dimostrativi in produzione.
- Scontrini: tabella desktop esercente/data/importo/stato/azioni, card mobile; stati processing, bozza, confermato, annullato ed errore coerenti con il dominio. Ricerca e filtri con dataset/API effettivamente supportati, niente filtri apparentemente globali che agiscono solo sulla pagina corrente. Acquisisci scontrino primary e Inserisci a mano secondary. Dati mancanti = «—» / «Da inserire», non zero.
- Acquisizione: camera/upload, preview e rimozione secondo capacità esistenti, feedback caricamento e coda, retry previsto, inserimento manuale alternativo. Non cambiare flussi upload o processing.

### Editor scontrino — priorità UX massima

Desktop: split view immagine sinistra (default circa 40%, ridimensionabile nell'intervallo già supportato o equivalente), editor a destra. Foto originale sticky/sempre raggiungibile, zoom e navigazione immagini, scroll indipendente dei pannelli entro viewport senza scroll annidati inutili. Evidenziare in arancione il riferimento selezionato, gli altri con overlay discreto attivabile/disattivabile. Mantenere corrispondenza coordinate in zoom/resize e sincronizzazione bidirezionale riga/evidenza; rispettare la distinzione tra bounding box effettiva e stimata. Non falsificare l'immagine o il dato originale.

Quadratura compatta e sempre visibile durante revisione: totale stampato, calcolato, scostamento, stato. Valore mancante = trattino, mai inventato. Non interpretare quadratura esatta come prova di completezza.

Navigazione interna: **Anomalie · Articoli · Dati scontrino · Pagamenti**; conteggio anomalie reali. Separata dalle tab di versione Bozza/Pubblicato/Storico. Mostrare Anomalie per default se presenti, altrimenti Articoli (non cambiare tab automaticamente dopo ogni modifica). Azioni contestuali portano al controllo corretto e all'evidenza esistente: correggi, aggiungi riga, associa/proponi, gestisci duplicato. Nessuna correzione automatica nuova. Non confondere alias sconosciuto con errore contabile bloccante.

Articoli: tabella compatta/editing inline se praticabile con binding attuali, quantità, prezzo, importo, stato riconoscimento e azioni. Dettagli tecnici/IVA e campi secondari progressivi, preservando tutti i campi e le possibilità di modifica già presenti. Dati scontrino e pagamenti: separati, editabili solo se autorizzati. Pagamenti/ticket e sconti rimangono concetti distinti. Preservare decimal, revisioni, dirty state e tutte le regole del ledger.

Footer sticky: stato bozza/modifiche, Salva bozza (secondary), Conferma scontrino (primary). Non inventare regole di blocco o bypassare quelle attuali; mostrare motivo di indisponibilità e rispettare conferma esplicita, concorrenza/idempotenza, error handling e reload. Non perdere modifiche passando fra tab. Pubblicato e storico restano read-only secondo il dominio; void e duplicati restano disponibili con protezioni esistenti.

Mobile: niente split orizzontale forzato. Quadratura compatta, foto apribile come pannello/overlay a schermo intero con ritorno all'elemento selezionato, tab o sezioni scorrevoli accessibili, footer che non copra input e tastiera. Mantenere riferimenti e review anche senza foto (inserimento manuale).

### Spesa, storico e prezzi

Filtri periodo/valuta/insegna compatti; riutilizzare query e normalizzazione esistenti. KPI e trend soltanto con dati supportati; storico acquisti leggibile, tabella e card responsive. Distinguere prezzi personali da osservazioni di mercato, valuta/base normalizzata, formato e periodo; nessuna aggregazione fra unità incompatibili. Empty state utile con azione pertinente e nessuna statistica inventata. Prezzi e importi formattati secondo locale/valuta già gestiti.

### Catalogo, proposte, nutrizione, curatela e amministrazione AI

Uniformare page header, toolbar, form, liste, badge, modali, errori, conferme e gerarchia visiva. Conservare flussi di ricerca, proposta, alias, verifica, merge e audit. Nutrizione: mantenere separazione basi e provenienza. Admin AI: layout compatto per specialista con modello corrente, capability/contratto, selezione, stato salvataggio e feedback; non esporre endpoint/credenziali, non cambiare assegnazione immutabile dei job esistenti. Impostazioni: preferenze e consenso pubblicazione prezzi chiari, senza alterare default, revoca o autorizzazioni.

## 6. Work breakdown structure

Effort indicativo di lavoro assistito da agenti; non SLA. ID UIxx autonomi, non rinumerare i task Txx della baseline. Dipendenze fra task riportate di seguito.

| ID | Task | Dipende da | Effort | Output verificabile |
|---|---|---|---:|---|
| UI01 | Design token, temi, font, reset layout | — | 1–2 h | Palette completa, tipografia, focus, contrasto |
| UI02 | Monogramma b e master asset | UI01 (palette) | 1–2 h | SVG, lockup, favicon, PNG e tavola verifica |
| UI03 | Shell e navigazione responsive | UI01 | 2–3 h | Sidebar/drawer/bottom nav, ruoli, route, tema |
| UI04 | Primitive UI riutilizzabili | UI01 | 1–2 h | Page header, button, badge, field, toolbar, empty/loading/error, tabella/card |
| UI05 | Panoramica, elenco e acquisizione | UI03/UI04 | 2–3 h | Dati reali disponibili, flussi conservati |
| UI06 | Editor review scontrini | UI03/UI04 | 3–5 h | Split view, quadratura, tab, footer, evidence |
| UI07 | Spesa, storico, prezzi | UI03/UI04 | 2–3 h | Filtri e risultati coerenti, responsive |
| UI08 | Catalogo, nutrizione, proposte, curatela, admin, settings/login | UI03/UI04 | 2–3 h | Tutte le pagine allineate, grant invariati |
| UI09 | PWA, asset Android e affinamento mobile | UI02/UI03/UI05–08 | 1–2 h | Manifest, asset, mobile browser; APK se pipeline pronta |
| UI10 | Regressioni, review visiva e integrazione | UI01–09 | 2–3 h | Build, test, screenshot, diff, handoff |
| | **Totale** | | **17–28 h** | |

### File di partenza (percorsi verificati)

- UI01/04: `src/frontend/src/styles.css`, `src/frontend/src/app/theme.ts`, eventuali componenti shared nuovi sotto `src/frontend/src/app/shared/` o struttura coerente con repo.
- UI02/09: `src/frontend/public/`, `src/frontend/src/index.html`, `src/frontend/angular.json`, configurazione service worker/Capacitor effettiva.
- UI03: `src/frontend/src/app/app.html`, `app.ts`, `routes.ts`, `auth/session.ts`; navigazione duplicata nei template delle feature. Evitare di modificare `session.ts` se non necessario per l'esposizione read-only dei dati già presenti.
- UI05: `src/frontend/src/app/home.{html,ts}`, `receipts/receipt-capture.{html,ts}`, `receipts/receipts.css`.
- UI06: `src/frontend/src/app/receipts/receipt-detail.{html,ts}`, `receipt-evidence.{html,ts}`, `receipt-resolution.{html,ts}`, `receipts.css`. Coordinare ownership CSS con UI05.
- UI07: `src/frontend/src/app/prices/` (`spending`, `personal-prices`, `market`, `prices.css`).
- UI08: `src/frontend/src/app/catalog/`, `proposals/`, `curation/`, `nutrition/`, `settings/`, `admin/`, `auth/login.*`.
- UI10: `tests/smoke/receipt-browser.mjs`, script/fixture frontend e workflow CI esistenti. Individuare i comandi canonici leggendo AGENTS e documentazione, senza inventare script npm.

### Esecuzione agentica

1. Coordinatore legge `AGENTS.md`, `docs/INDEX.md`, taskboard e LATEST correnti. Verifica HEAD, worktree, attività concorrenti, baseline build/test, cattura screenshot sintetici iniziali. Non alterare file personali o ambiente personale attivo.
2. Fase A: UI01 poi UI03/UI04; UI02 in parallelo dopo congelamento palette. Un solo owner dei CSS globali/shell. Il coordinatore integra fondamenta e congela convenzioni.
3. Fase B: massimo tre worker, ownership disgiunta: UI05/UI06 insieme o seriali per evitare conflitti nel modulo receipts; UI07; UI08. Coordinator rivede screenshot e diff; eventuali modifiche condivise passano dal suo worktree.
4. Fase C: UI09/UI10, correzioni mirate, evidenze, CI, consegna sul ramo UI; integrazione su dev differita secondo AGENT-EXECUTION.md. Nessuna delega ricorsiva, niente rilettura integrale delle specifiche per ogni worker. Riutilizzare routing e modelli configurati nel progetto (verificarne disponibilità), worker di implementazione per codice e UI/browser per review.

Commit incrementali suggeriti: `feat(ui): establish orange design system`, `feat(brand): add bBasket monogram assets`, `feat(ui): introduce responsive app shell`, `feat(ui): redesign receipt workflows`, `feat(ui): align remaining feature screens`, `test(ui): verify responsive redesign`.

## 7. Verifiche e Definition of Done

Test lean: preferire smoke browser esistente, fixture sintetiche e controlli mirati; nessuna nuova suite mastodontica o benchmark AI. Prima e dopo, usare la pipeline reale, ad esempio in `src/frontend` i comandi presenti nel package.json: `npm run lint`, `npm run typecheck`, `npm run api:check`, `npm run build`. Installare da lockfile se necessario, senza aggiornamenti non pertinenti. Eseguire i browser smoke con procedura canonica e CI richiesta dal repository. Non dichiarare verde ciò che non è stato eseguito.

| Controllo | Criterio di accettazione |
|---|---|
| Layout | Desktop 1440×900 e 1280×800; tablet 768×1024; mobile 390×844, 375×812 e 320 px di larghezza. No overflow orizzontale della pagina; eventuale scroll tabellare locale esplicito. |
| Temi | Light/dark/system coerenti su tutte le route, persistenza al reload, variazione OS in modalità sistema. |
| Accessibilità | Contrasto reale, focus visibile, tab/shift-tab, Enter/Space, ESC nei dialog, label dei campi, semantica degli stati, zoom testo 200%, touch target adeguati. |
| Navigazione | Menu attivo, deep link, reload, back, login/logout, sessione scaduta; grant curatore/admin distinti e accessi negati invariati. |
| Scontrino | Upload/manuale, processing, errore/retry, bozza, foto/evidenza e zoom/resize, quadratura, salvataggio, conferma, duplicato, pubblicato/storico/void: regressioni assenti nei flussi coperti. |
| Review | Tab preservano input e dirty state; anomalie conducono a controlli reali; footer non copre campi; tutte le azioni preesistenti restano raggiungibili. |
| Spesa e catalogo | Filtri, importi/valute, prezzi normalizzati, proposte, nutrizione, consensi, admin AI coerenti; nessun dato fittizio o leak inter-workspace. |
| Branding | Monogramma nitido, b riconoscibile, favicon, manifest e asset aggiornati; verifica standalone PWA e launcher Android solo se ambiente disponibile. |
| Qualità | Build/lint/typecheck/API check e smoke rilevanti verdi; diff senza modifiche backend/schema/contratti non autorizzate; CI e handoff aggiornati. |

Screenshot obbligatori (sintetici, senza dati personali): desktop light/dark di scontrini e review; mobile light/dark di home e review; spesa, catalogo e admin AI; logo su fondi diversi. Verificare visivamente almeno una volta ogni route in entrambi i temi e mobile; non occorre archiviare screenshot di ogni combinazione. Usare output locale privato per materiale reale. Non committare foto di scontrini, trascrizioni reali, credenziali, indirizzi privati o log con dati personali. In repo solo evidenza sanitizzata e asset di prodotto.

### Gate dedicato proposto: UI-G1

PASS solo quando UI01–10 sono verificati, con evidenze dei controlli applicabili e approvazione visiva del committente. Una prova fisica Android mancante deve risultare esplicitamente PENDING/BLOCKED per quella piattaforma: non impedisce di terminare il codice web, ma non autorizza a dichiarare accettazione complessiva o G6 PASS. Non modificare la baseline G0–G6 per sostituirla con UI-G1.

## 8. Integrazione e release

- Branch dedicato da `dev` corrente, commit piccoli e review. Non fare reset al commit ispezionato, force push, merge in main, deploy o tag release non autorizzati.
- Il redesign non deve interrompere il lavoro su T33, la preparazione release o gli ambienti di collaudo esistenti. Usare uno stack isolato e fixture sintetiche. Nessuna modifica globale a Sparky; nessun nuovo job reale per sole verifiche grafiche.
- Se la beta non è ancora taggata e il redesign è stato accettato, il committente può includerlo nella beta. Altrimenti usare una release successiva; non ritardare o sovrascrivere una release già pubblicata senza decisione esplicita.
- Dopo verifiche, push solo ramo UI; integrare in `dev` solo dopo conclusione del parser e autorizzazione esplicita, secondo AGENT-EXECUTION.md. Aggiornare il checkpoint/handoff con commit, task UI conclusi, test realmente eseguiti, screenshot, difetti e blocker residui. La versione del prodotto e G6 restano governati dal processo di release esistente.

## 9. Prompt di avvio per Codex

> Lavora nel worktree separato del ramo remoto feature/ui-redesign già esistente. Leggi AGENTS.md, docs/design/UI-UX-REDESIGN-1.0.md, DESIGN-SYSTEM.md e AGENT-EXECUTION.md nella stessa directory. Implementa UI01–UI10, usa i mockup pertinenti, coordina i subagenti con routing e contesto minimo, aggiorna solo board/handoff UI. Usa fixture fake, non Sparky. Non interferire con parser, dev o main; push solo ramo UI e consegna per accettazione. Merge successivo solo coordinato e autorizzato.

## 10. Decisioni e limiti del piano

Approvati dall'utente: direzione arancione, redesign descritto nella conversazione e scelta Monogramma b. Proposte operative introdotte qui: ID UI01–10, branch, stime, token di supporto, breakpoints, criteri di verifica, UI-G1 e distribuzione dei worker. Sono scelte reversibili e non modificano la baseline funzionale. La forma finale del logo sarà prodotta in UI02. Verifica repository effettuata in sola lettura su dev al commit indicato, non verifica del worktree locale né esecuzione di build/test. Il presente bootstrap aggiunge documentazione, mockup e asset di riferimento sul ramo UI; non modifica codice applicativo né dichiara test eseguiti.