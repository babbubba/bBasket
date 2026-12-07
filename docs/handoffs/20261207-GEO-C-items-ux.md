# Handoff GEO-C / UX revisione compatta degli articoli / subagent

- Timestamp UTC: 2026-12-07
- Parent session ID / task packet path: sessione coordinatore (prompt diretto, nessun packet su disco)
- Handoff file destination and transfer to coordinator (source + canonical path): docs/handoffs/20261207-GEO-C-items-ux.md (scritto direttamente nel working tree di `dev`, non committato)
- Active lock paths / claimed UTC: nessuno (solo analisi, nessun file di codice toccato)
- Autore/role (coordinator/subagent): subagent, analisi UX (sola lettura)
- Requested / actual model ID and effort (Unknown if not exposed), profile, routing reason: richiesto non specificato / effettivo claude-opus-5-5, effort Unknown; analisi UX con misure live e mockup
- Escalation (prior attempts, cause, next model) / delegation count: nessuna / 0
- Usage metrics if exposed: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD (or uncommitted diff): `dev`, start 518bfa8, end 518bfa8; unico file nuovo non tracciato: questo handoff
- Assigned task, R IDs, gate, owner: GEO-C, analisi UX della revisione articoli (schermata dettaglio scontrino, scheda «Articoli»); nessun gate; owner coordinatore
- Stato proposto: REVIEW (analisi e proposta complete; implementazione non iniziata)
- Handoff precedenti consultati: nessuno (perimetro solo frontend)
- Spec/ADR e versione consultate: AGENTS.md (Baseline 3.4); codice `src/frontend/src/app/receipts/receipt-detail.{html,css,ts}`, `receipt-evidence.{html,ts}`, `receipts.css`, `src/styles.css`, `home.html`

## Scope e risultato
Obiettivo: misurare sul demo live (sola lettura) quanto spazio occupa oggi la revisione delle voci e proporre un layout operativo compatto con mockup, task di implementazione e criteri misurabili. Fuori perimetro: modifiche al codice, salvataggi/conferme/rielaborazioni sul demo, modifiche API.

Fatti verificati (demo live, scontrino di prova con 27 righe, 5 «da verificare»; harness Playwright privato; nessun salvataggio, conferma o rielaborazione: solo clic sulla scheda «Articoli» e apertura/chiusura di righe):

### Misure dello stato attuale
Il tema non cambia la geometria: chiaro e scuro danno numeri identici.

| Viewport | Righe visibili al caricamento | Righe visibili chiuse (prima riga sotto la barra sticky) | Con 1 riga aperta | Altezza riga aperta | Area utile per le righe | Ingombro di header, barre e footer |
|---|---|---|---|---|---|---|
| 1280×720 chiaro/scuro | 0 | 6 | 0 (la riga aperta non entra) | 676 px | 408 px | 312 px sticky (60 header app + 170 Quadratura e schede + 82 footer) |
| 1366×768 chiaro/scuro | 0 | 7 | 0 | 676 px | 456 px | 312 px |
| 1440×900 chiaro/scuro | 1 | 9 | 0 | 676 px | 588 px | 312 px |
| 1920×1080 chiaro/scuro | 4 | 13 | 3 | 643 px | 768 px | 312 px |
| 375×812 chiaro/scuro | 0 | 3 | 0 | 1068 px | 295 px | 517 px (56 header + 270 sticky, cioè Quadratura 156 e schede su 2 righe 102, + 134 footer + 57 barra di navigazione) |

Dettagli:
- Al caricamento, prima delle righe ci sono: header dell'app (60 px), link «Scontrini» e intestazione (circa 88+66 px), schede di versione (45 px), banner «Lettura incompleta» (62 px), Quadratura e schede (170 px), «Confronta con la bozza precedente» (94 px), titolo «Voci» (44 px) e il sottotitolo «Da verificare». A 1366×768 la prima riga parte a 767 px, quindi fuori dallo schermo.
- Una riga chiusa è una card alta 48 px più 9 px di margine. Una riga normale aperta è alta 483 px: titolo 44, «Stampato» 19, 6 campi su 2 colonne (Descrizione 137, gli altri 67 ciascuno). Una riga da verificare aperta, con il riquadro «Importo da verificare» e «Confermo l'importo», arriva a 676 px.
- Su mobile i nomi lunghi vanno a capo con l'etichetta, quindi le righe chiuse sono alte 48, 86 o 67 px.
- Scorrimento: c'è un solo contenitore che scorre (`ion-content`). Il pannello foto è `position: sticky` e resta fermo; il suo `image-viewport` scorre da solo ma è limitato a `min(57dvh, 37rem)`, cioè 438 px a 1366×768. L'elenco delle voci invece scorre con tutta la pagina. Nella stessa scheda, sotto le voci, ci sono «Riconoscimento prodotti» (5061 px) e il pannello di conferma (245 px). A 1280×720 il pannello foto (665 px) è tagliato di 5 px.
- Ordine delle righe: prima quelle da verificare, poi «Altre voci (22)» dentro un `<details>`. L'ordine quindi non segue quello della foto.
- La sincronizzazione riga↔foto esiste già: `chooseLine` imposta `selection`, `receipt-evidence.center()` centra il riquadro e il clic sul riquadro chiama `selectPhotoLine`, poi `chooseLine(reveal)`. Non ci sono scorciatoie da tastiera: zero elementi con `aria-keyshortcuts`. Lo splitter è un `input range` 30–62 %, non un separatore trascinabile.
- Lo sconto non è un campo della riga (`ReceiptLineInput` non lo prevede). Le promozioni stampate arrivano come `lineAnnotations` e oggi sono mostrate come testo sotto la card.

Criteri del task:
- Diagnosi con misure: PASS (tabella sopra).
- Proposta di design: PASS (sotto).
- Mockup e screenshot: PASS (scratchpad, vedi Evidenze).
- Task di implementazione, dipendenze, stima e criteri di accettazione: PASS (sotto).

### Diagnosi
Lo spazio non si perde per il font ma per la struttura:
1. Header verticale ridondante: intestazione, schede di versione, banner e confronto occupano circa 300 px prima della barra sticky.
2. Barre sticky alte (170 + 82 px) che mostrano solo 3 importi e 2 pulsanti.
3. Righe a card con campi impilati da 40–44 px e etichette sopra: la modifica richiede di aprire la riga, e una riga aperta riempie tutto lo spazio.
4. Un solo scorrimento per tutta la pagina: le voci si mescolano con le sezioni secondarie (riconoscimento prodotti, conferma).
5. Raggruppamento «Da verificare / Altre voci» che rompe l'ordine dello scontrino e nasconde 22 righe dentro un `<details>`.

### Proposta: layout compatto
**Desktop (≥ 64rem), modalità compatta predefinita**
- Barra della pagina da 44 px, una sola riga: «‹ Scontrini» · stato della bozza · insegna (h1 da 1.125rem) · selettore Bozza/Pubblicato/Storico · indicatore «⚠ Lettura incompleta» che apre la spiegazione · spazio · menu «Altro ▾» (Confronta bozza precedente, Rielabora immagini, Annulla bozza, Annulla scontrino; il pannello azione resta quello attuale). Sostituisce intestazione, schede, banner e confronto (circa 267 px).
- Area di lavoro ad altezza fissa (`100dvh` meno header e barra della pagina), divisa in tre colonne: pannello immagine | splitter | pannello revisione. Ciascun pannello ha un proprio scorrimento (`overflow: auto; overscroll-behavior: contain`) e la pagina non scorre più. Se l'altezza è sotto 37.5rem (zoom o finestra bassa) si torna allo scorrimento di pagina, come avviene oggi a `max-height: 35rem`.
- Pannello immagine: barra da 36 px con Originale, pagina, zoom −/+, «Riquadri» e una ⓘ per la legenda (oggi è un paragrafo da 38 px). La viewport dell'immagine occupa tutta l'altezza rimasta, al posto del limite di 57dvh. Sotto c'è una striscia da 32 px con il frammento della riga selezionata e «Posizione rilevata/stimata».
- Splitter: elemento `role="separator"` con `aria-orientation="vertical"` e `aria-valuenow/min/max/text`. Si trascina col puntatore (pointer capture) o si sposta con le frecce ±2 %, Home/End; il doppio clic ripristina il 40 %. Intervallo 25–65 %. Il rapporto viene ricordato in `localStorage` (protetto da try/catch: è una comodità del singolo utente). Riusa il signal `ratio` già esistente.
- Barra di revisione persistente (82 px, in cima al pannello e fuori dallo scorrimento):
  - Riga 1: Stampato · Calcolato · Δ scostamento, con lo stato Quadra/Da verificare/Da ricalcolare; poi «Salva» (Ctrl+S) e «Conferma… [n]». Il pulsante Conferma apre un popover/dialog con quanto oggi sta in `confirm-panel` e nel footer: motivi bloccanti (`confirmBlockers`), «Ho verificato tutte le pagine e le voci», motivo dello scostamento e il pulsante finale «Conferma scontrino» o «Conferma con scostamento». Il messaggio di stato del footer diventa `aria-describedby` del pulsante.
  - Riga 2: schede Articoli (27) / Anomalie (13) / Dati / Pagamenti. Restano il tablist e `moveReviewTab` attuali; con un editor stretto le etichette si accorciano. Poi il filtro «Da verificare N» (`aria-pressed`), la navigazione ▲ «i/N» ▼ e il pulsante «Tasti» con l'elenco delle scorciatoie.
- Tabella delle voci: un vero `<table>` con intestazione sticky da 30 px, righe da 32 px e celle da 26 px che sembrano testo finché non si passa sopra o si mette il fuoco (bordo, `outline` di focus a 2 px). Ordine come sullo scontrino (`sequence`), così il confronto con la foto procede dall'alto in basso. Colonne:
  - Stato: icona da 20 px con testo per lettori di schermo. «!» importo da verificare, «?» tipo da classificare, «✓» importo confermato; più una striscia laterale ambra sulle righe da verificare.
  - Descrizione: input, con badge «AI» per il nome suggerito e «promo» per le annotazioni.
  - Tipo (select), Q.tà, Un., Prezzo un., Importo (in grassetto).
  - Pulsante ▸ per aprire i dettagli (`aria-expanded`/`aria-controls`).

  Con una container query, sotto 34rem di larghezza dell'editor (splitter spostato o finestra stretta) Tipo e Un. passano nel dettaglio della riga.
- Dettaglio espandibile, solo quando serve (circa 100–140 px contro 483–676 di oggi):
  - Testo stampato in monospazio.
  - Blocco compatto «Importo da verificare» con le stesse condizioni di oggi: «Confermo l'importo» visibile solo se `canAttestAmount`; i messaggi per importo mancante, importo modificato e «salva prima» restano.
  - «Vedi anomalia» per ogni anomalia collegata, la nota sul nome suggerito dall'AI, le annotazioni stampate, lo stato del riconoscimento prodotto, «Mostra nella foto» e «Rimuovi riga».

  Quando si naviga tra le righe da verificare, il dettaglio si apre da solo.
- Sezioni secondarie chiuse in fondo allo scorrimento: «Riconoscimento prodotti (N da verificare)» (componente `receipt-resolution` invariato dentro un `<details>`), «Confronta con la bozza precedente», suggerimenti per righe simili come banner compatto e anomalie risolte (sono già un `<details>`).
- Scorciatoie, tutte con modificatore per rispettare WCAG 2.1.4 (niente scorciatoie di un solo carattere) e attive anche col fuoco dentro un input:
  - Alt+↓/↑: riga successiva/precedente.
  - Alt+Shift+↓/↑: prossima/precedente da verificare, con apertura del dettaglio.
  - Alt+Invio: apre o chiude il dettaglio.
  - Alt+F: filtro «Da verificare».
  - Ctrl+S: Salva bozza.
  - Esc: chiude il dettaglio o il popover.

  Sono dichiarate in `aria-keyshortcuts` ed elencate nel popover «Tasti».
- Sincronizzazione con la foto: il fuoco su una cella seleziona la riga (`focusin` → `chooseLine`) e `receipt-evidence` centra il riquadro, scorrendo solo la viewport dell'immagine. Il clic su un riquadro seleziona la riga, disattiva il filtro se la riga era nascosta, la porta in vista con `scrollIntoView({block:'nearest'})` dentro il pannello (con `scroll-margin-top` pari all'intestazione sticky) e mette il fuoco sulla prima cella. Con `prefers-reduced-motion` lo scorrimento non è animato.

**Tablet (48–64rem):** stessa tabella con container query; la foto si apre nel dialog esistente («Foto» nella barra della pagina) centrata sulla riga selezionata; pagina che scorre con la barra di revisione sticky.

**Smartphone (< 48rem):**
- In alto, sticky: barra di revisione con Quadratura su una riga (Stampato · Calcolato · Δ, circa 40 px) e schede compatte (40 px).
- Elenco a due righe da 55 px per voce: descrizione e importo; sotto «q un × prezzo» con i chip AI, promo e «Importo da verificare». Sopra l'elenco: «N voci · Solo da verificare (n) · + Riga».
- Il tocco su una voce apre un bottom sheet di modifica con campi da 44 px e la navigazione ‹ i/N › nell'intestazione, oltre a «Confermo l'importo», «Mostra nella foto» e «Rimuovi riga». Preferire `ion-modal` con `breakpoints` (Ionic 9, riuso di libreria) a un dialog fatto a mano.
- In basso, sticky sopra la barra di navigazione: «Salva bozza» e «Conferma… (n)».

**Righe visibili attese** (misurate sul mockup con la stessa shell dell'app: sidebar 240, header 60; su mobile header 56 e barra di navigazione 57):

| Viewport | Righe chiuse | Con 1 riga aperta | Oggi (chiuse / aperta) | Ingombro di barre e intestazioni |
|---|---|---|---|---|
| 1280×720 | 15 | 10 | 6 / 0 | 156 px (44+82+30) contro 312 sticky e circa 700 al caricamento |
| 1366×768 | 16 | 12 | 7 / 0 | 156 px |
| 1440×900 | 21 | 16 | 9 / 0 | 156 px |
| 1920×1080 | 26 | 23 | 13 / 3 | 156 px |
| 375×812 | 9 dopo lo scorrimento dell'intestazione | 9 (la modifica avviene nel sheet, l'elenco resta) | 3 / 0 | 81 in alto + 57 in basso |

Su desktop i valori sono visibili subito al caricamento, perché la pagina non scorre.

### Accessibilità
- Ogni cella ha un nome accessibile con colonna e numero di riga (per esempio `aria-label="Quantità, riga 3"`, oppure `aria-labelledby` con l'id dell'intestazione e della riga).
- Si usa una tabella con input nativi, non un ARIA grid: la tastiera resta quella standard (Tab) più le scorciatoie con modificatore.
- La riga selezionata ha `aria-current="true"`.
- Il pattern tablist resta quello attuale.
- Il conteggio «i/N» è in una regione `aria-live="polite"`.
- Le icone di stato hanno testo nascosto per i lettori di schermo; i colori non sono l'unico segnale (simbolo più striscia).
- Bersagli ≥ 24×24 px (WCAG 2.5.8); su mobile 44 px nel sheet.
- I token colore e il contrasto restano quelli attuali (arancione `--color-action`, pulsante pieno `#c2410c` anche in tema scuro).
- Focus sempre visibile.
- Con zoom 200 % o altezza ridotta si torna allo scorrimento di pagina.
- Una densità «Comoda» (righe da 40 px) può essere un'opzione per utente; facoltativa, non necessaria per l'accettazione.

### Task di implementazione (frontend)
| ID | Contenuto | File | Modello suggerito | Ore AI-assistite |
|---|---|---|---|---|
| UXC-1 | Barra della pagina compatta: back link, stato, h1, versioni, indicatore lettura incompleta/estrazione fallita, menu «Altro» per il ciclo di vita e il confronto | `receipt-detail.html` (righe 1–30, 55–61, 185–197, 414–443), `receipts.css`, `home.html` e `home.css` (back button) | Sol | 4 |
| UXC-2 | Area di lavoro ad altezza fissa con due scorrimenti indipendenti e fallback per altezze basse; pannello foto flex; ricalcolo di `scroll-margin` | `receipt-detail.css`, `receipt-detail.html` (`imagePane`), `receipt-evidence.html` (barra da 36 px, legenda in ⓘ, striscia frammento), `receipts.css` (`.image-viewport`) | Sol | 5 |
| UXC-3 | Splitter accessibile al posto del range | nuovo `receipts/review-splitter.ts` (directive o componente standalone), `receipt-detail.ts` (`ratio` e persistenza) | Sol | 3 |
| UXC-4 | Barra di revisione: Quadratura inline, Salva, «Conferma…» con popover (contenuto di `confirm-panel` e messaggi del footer), schede compatte, filtro, navigazione, «Tasti» | `receipt-detail.html/.css/.ts` | Sol | 5 |
| UXC-5 | Tabella delle voci con celle modificabili, stato, chip, dettaglio espandibile con attestazione, anomalie, AI, annotazioni e rimozione; container query | nuovo `receipts/receipt-lines.{ts,html,css}` (input Signals: lines, selection, editable, busy, locked, flags; output: setLine, setDescription, select, attest, remove, showAnomaly); `receipt-detail.html` (sostituisce `lineEditor`, `flagged`/`regular`) | Sol (effort alto) | 10 |
| UXC-6 | Navigazione e tastiera: `step(dir, soloDaVerificare)`, signal del filtro, contatore, handler `keydown` sull'host, reveal dentro il pannello, reduced motion | `receipt-detail.ts`, `receipt-lines.ts` | Sol | 3 |
| UXC-7 | Smartphone: elenco a due righe, bottom sheet `ion-modal` con prev/next, barra azioni in basso, «Foto» che apre il dialog esistente; tablet con tabella e foto in dialog | `receipt-lines.*`, `receipt-detail.*` | Terra | 7 |
| UXC-8 | Sezioni secondarie chiudibili: riconoscimento prodotti con conteggio, confronto bozza, banner righe simili | `receipt-detail.html`, eventualmente `receipt-resolution.html` (solo il contenitore) | Luna | 2 |
| UXC-9 | Verifica: script Playwright di misura ripetibile (righe visibili e assenza di scorrimento di pagina, 5 viewport × 2 temi), giro da tastiera, regressione funzionale, controllo a11y, `npm run lint`, `typecheck`, `build`; verifica nel browser desktop e mobile | harness privato (non nel repo: contiene credenziali) | Sol + Luna | 5 |
| UXC-R | Review UX/a11y/architettura del diff | — | Astra | 2 |

Totale stimato: 46 h AI-assistite (intervallo 38–52). Ordine consigliato: 2 → 3 → 5 → 4 → 6 → 1 → 8 → 7 → 9, con R alla fine. Da 2 a 6 si ottiene già il beneficio desktop.

**Dipendenze backend:** nessuna. La sincronizzazione con la foto usa `extraction().review.lineSources`, `fragments` e `selection`, già presenti. Le righe da verificare sono calcolate lato client dallo stato del server (`amountAssociation`, `issues`, `kind`) come oggi. Uno sconto modificabile come colonna richiederebbe un campo API nuovo e non viene proposto: lo sconto resta visibile come chip o annotazione stampata.

### Criteri di accettazione misurabili
Si misurano con lo script UXC-9 su una bozza di prova con almeno 27 righe, in tema chiaro e scuro.
1. 1366×768: almeno 15 righe interamente visibili nel pannello delle voci al caricamento della scheda Articoli, senza scorrere la pagina; almeno 10 con una riga da verificare aperta.
2. 1280×720: almeno 13 righe chiuse e almeno 8 con una aperta. 1440×900: almeno 19. 1920×1080: almeno 24, o tutte se sono meno.
3. 375×812: almeno 8 righe visibili dopo lo scorrimento dell'intestazione (almeno 6 al caricamento); nessuno scorrimento orizzontale (`scrollWidth == clientWidth`), anche col bottom sheet aperto.
4. Con larghezza ≥ 64rem e altezza ≥ 600 px la pagina (`ion-content`) non scorre. Pannello immagine e pannello voci scorrono ciascuno per conto proprio: scorrerne uno non sposta l'altro.
5. Quadratura (Stampato, Calcolato, Scostamento e stato), Salva e Conferma restano sempre visibili su desktop a qualsiasi posizione di scorrimento; su mobile la Quadratura è sticky in alto e le azioni sticky in basso.
6. Splitter: `role=separator` con valore ARIA aggiornato; frecce, Home/End e trascinamento funzionano; intervallo 25–65 %; la posizione sopravvive al ricaricamento; la pagina resta leggibile anche senza storage.
7. Sincronizzazione: selezionare una riga centra il suo riquadro nella foto senza muovere il pannello voci. Cliccare un riquadro seleziona la riga, la porta in vista dentro il pannello (non nella pagina) e disattiva il filtro se la riga era nascosta.
8. Il filtro «Da verificare N» mostra esattamente le righe `isFlagged()`; N e «i/N» sono coerenti.
9. Le scorciatoie elencate funzionano anche dentro gli input; nessuna scorciatoia di un solo carattere; tutte sono elencate nel popover e in `aria-keyshortcuts`.
10. Parità funzionale, verificata con un giro di regressione su una bozza di prova:
    - «Confermo l'importo» con le stesse condizioni di oggi; Vedi anomalia/Vai alla riga.
    - Badge e nota del nome AI, annotazioni, «Applica a righe simili».
    - Aggiungi/Rimuovi riga, Tipo.
    - Schede Anomalie, Dati (con il fuoco su `issueFields`) e Pagamenti; decisione sul duplicato.
    - Motivi bloccanti, attestazione delle pagine, motivo dello scostamento, Conferma normale e con scostamento.
    - Annulla bozza, Rielabora, Annulla scontrino; viste Pubblicato e Storico invariate.
11. Accessibilità: nome accessibile per ogni cella, `aria-expanded` e `aria-controls` sui pulsanti di dettaglio, `aria-current` sulla riga selezionata, focus visibile, bersagli ≥ 24 px, reduced motion rispettato, nessuna violazione grave di axe (se disponibile).
12. `npm run lint`, `npm run typecheck` e `npm run build` con exit code 0.

## Modifiche
Nessuna modifica al codice o alla configurazione del repository. Unico file nuovo: questo handoff (non tracciato, non committato). Mockup, script e screenshot sono nello scratchpad di sessione, fuori dal repo: gli screenshot del demo contengono uno scontrino reale e non vanno nel repo.

## Test ed evidenze
| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| `node ui.mjs gc-measure.mjs` (misura dello stato attuale, 5 viewport × 2 temi) | demo live, Chromium headless, sola lettura | 0 | PASS (dati raccolti) | scratchpad `geo-c/shots/cur-*-{load,collapsed,expanded}.png` (privati) |
| `node ui.mjs gc-extra.mjs` (altezza della riga normale aperta e delle sezioni) | demo live, sola lettura | 0 | PASS | output: riga aperta 483 px, resolution 5061 px, confirm panel 245 px, 0 scorciatoie |
| `node render.mjs` (render e misura del mockup) | file locale, Chromium headless | 0 | PASS, 0 errori JS, nessun overflow orizzontale, nessuno scorrimento di pagina su desktop | scratchpad `geo-c/shots/mock-*.png` |

Nessuno screenshot o dato del demo è nel repo. Test non eseguiti: lint, typecheck e build (nessun codice modificato); axe (non installato).

## Blocchi/rischi
- Rischio di regressione alto in `receipt-detail` (565 righe di template e 1073 di TS), soprattutto nei flussi di conferma, attestazione e anomalie. Il frontend non ha unit test, quindi la regressione si affida al giro Playwright e browser previsto in UXC-9.
- Calcolo dell'altezza con `ion-content`, safe area e `100dvh`; tastiera virtuale sul sheet mobile (`ion-modal` la gestisce).
- `scroll-margin` (oggi 13rem/7rem) e la logica `reveal` di `chooseLine`, `showAnomaly` e `selectReviewSection` vanno adattati al nuovo contenitore di scorrimento.
- Decisioni da confermare col committente:
  - ordine delle righe: proposta ordine dello scontrino più filtro, al posto di «da verificare» in testa;
  - Conferma in popover o pannello inline;
  - comprimere automaticamente la sidebar nella revisione (+170 px di larghezza, facoltativo).
- Nessun lock aperto.

## Ripresa
Prossimo passo: il coordinatore valuta la proposta (eventualmente con Astra), sottopone le 3 decisioni al committente e assegna UXC-2, 3, 5 su un branch `feature/` da `dev`. Il mockup di riferimento e gli script di misura sono nello scratchpad (`geo-c/mockup-review-compact.html`, `geo-c/render.mjs`, `ui/gc-measure.mjs`); conviene copiarli in una posizione durevole privata se la sessione verrà chiusa. Non rifare le misure dello stato attuale: sono quelle della tabella.
Checklist: diff verificato (solo questo file), test registrati, segreti e dati privati esclusi (nessun nome di negozio, indirizzo o prodotto reale), handoff salvato, coordinatore da notificare.
