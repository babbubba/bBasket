# UI taskboard — indipendente dal parser

Owner unico coordinatore UI. Aggiornato il 10 dicembre 2026 su `origin/dev` `d25318e`. X2 e X3 sono gia' integrati in `dev` (`cb3b652`); il redesign e' integrato dal merge `2229267` del 2 dicembre, e i rami `feature/ui-redesign` e `feature/x3-review-catalog` non esistono piu' su `origin`. Anche il ramo di chiusura UI dell'8 dicembre (`docs/ui-close-20261208`) e' interamente contenuto in `dev`. [Evidenze e ripresa](UI-HANDOFF.md).

| ID | Stato | Note |
|---|---|---|
| UI01 | DONE | Inter 4.1 + OFL, palette e contrasti. Resa verificata in browser su 5 viewport e due temi. |
| UI02 | DONE | Tavola light/dark e asset SVG/PNG/ICO. Monogramma ispezionato a 16/24/28/32/48 px nei due temi (rasterizzazione ingrandita 8x): leggibile da 24 px in su; a 16 px tengono solo le varianti a due fessure, ed e' quella che l'app usa come favicon. Vedi sotto. |
| UI03 | DONE | Shell desktop/tablet/mobile, sidebar, bottom nav, Account e tema verificati in browser. |
| UI04 | DONE | Componenti `shared/ui` adottati nelle schermate catturate. |
| UI05 | DONE | Panoramica, scontrini e acquisizione verificate in browser. |
| UI06 | DONE | Editor riconciliato con la semantica X3. Split view, quadratura sticky, quattro schede, foto mobile e azioni verificate a 1440/1920/768/390/375 in chiaro e scuro. **Riverificato il 10 dicembre sull'editor riscritto da GEO** (circa 2 700 righe arrivate dopo la verifica precedente, mai provate dal vivo): due difetti di leggibilita' corretti, vedi sotto. |
| UI07 | DONE | Spesa, storico e mercato. Riverificati l'8 dicembre sull'albero corrente: i due ambiti di «Prezzi» erano fuori dallo smoke da settimane, vedi sotto. |
| UI08 | DONE | Catalogo, proposte, nutrizione, curatela, admin AI, login e impostazioni catturate senza eccedenza orizzontale. |
| UI09 | REVIEW | Fallback shell per le route client integrata (`ngsw-config.json`). Installazione PWA standalone e launcher Android non provati. |
| UI10 | DONE | Smoke sintetico allineato: 140/140 catture PASS, exit 0, nessuna eccedenza orizzontale. |
| UI-STACK | DONE | Stack isolato, seed, catture e stop verificati con bundle del ramo di integrazione e immagine API compatibile. Il 10 dicembre lo stack e' stato rifatto con **API ricostruita da sorgente**, dopo aver rimosso il blocco NU1902 descritto sotto. |
| UI-G1 | PENDING | Accettazione visiva del committente; non altera G0–G6. |

## Blocco fuori perimetro UI trovato il 10 dicembre: immagine API non costruibile

`Start-UiStack.ps1` non riusciva piu' a costruire l'API: `error NU1902: Warning As Error` su `Microsoft.AspNetCore.Identity.EntityFrameworkCore` 10.0.15 ([GHSA-47j5-f64q-w7xc](https://github.com/advisories/GHSA-47j5-f64q-w7xc), moderata). **La CI non lo vede**: `ci.yml` restaura con `-p:NuGetAuditLevel=high -warnaserror:NU1903,NU1904`, mentre il `Dockerfile` di produzione usa un `dotnet restore --locked-mode` semplice che eredita `WarningsAsErrors` con `NU1902` da `src/backend/Directory.Build.props`. Quindi **la CI e' verde ma l'immagine di `dev` non si costruisce**, e lo stesso vale per release e demo.

Correzione applicata nel worktree: famiglia ASP.NET Core da 10.0.15 a 10.0.16 e quattro `packages.lock.json` rigenerati con l'SDK del `Dockerfile` in container (l'host ha 10.0.403, `global.json` chiede 10.0.404). I diff dei lock contengono solo 10.0.15 → 10.0.16. **Non committato e senza validazione di test**: va deciso dal committente e fatto passare dalla CI.

## Difetti trovati e corretti il 10 dicembre 2026 (editor riscritto da GEO)

Le 140 catture passavano tutte anche prima di queste correzioni: lo smoke misura solo l'eccedenza orizzontale, nessuno di questi difetti e' rilevabile senza guardare le immagini.

| Difetto | Dove | Correzione |
|---|---|---|
| La riga di stato della barra di revisione tagliava con l'ellissi il motivo che blocca la conferma — «Indica il motivo dello scos…» — gia' a 1440 px, cioe' proprio l'indicazione che dice all'utente come sbloccarsi | `receipt-detail.css` `.status-line` | Due righe invece del taglio su una. L'altezza della barra e' gia' osservata da un `ResizeObserver` e scritta in `--review-toolbar-h`, quindi gli offset sticky restano corretti |
| Segnale di avviso attaccato al testo: «⚠Lettura incompleta». Angular con `preserveWhitespaces: false` elimina lo spazio fra i due `span` | `receipt-detail.css` `.read-flag` | La distanza passa a `gap` del flex, che sparisce da solo quando `.read-flag-text` e' nascosto alle larghezze ridotte |
| In Amministrazione AI la colonna descrittiva dello specialista restava a circa 370 px dentro una riga da 1 130 px: «Contratto receipt-/interpret-v5» spezzato a meta' parola e reasoning su tre righe | `ai-admin.css`, media query `75rem` | Frazioni della griglia da `1fr .6fr 1.2fr` a `1.7fr .7fr 1.1fr` |
| Nel mercato condiviso il separatore fra gli ultimi due link restava orfano a fine riga | `market.html` | Legato con `&nbsp;` al link che segue |

**Gia' risolti da GEO**, erano i tre rinviati dalla sessione dell'8 dicembre: niente piu' colori cablati in `receipt-detail.css`, niente piu' pannelli verdi in `receipts.css`, footer delle azioni con `env(safe-area-inset-bottom)`. Gli esadecimali rimasti in `receipts.css` sono quelli dei riquadri sovrapposti alla foto e restano giustificati: devono reggere su un'immagine qualsiasi, non su una superficie a tema.

## Difetti trovati in browser e corretti nella sessione dell'8 dicembre

| Difetto | Dove | Correzione |
|---|---|---|
| Titolo pagina in Georgia serif fino a 65 px, contro «H1 28px, niente serif» del design system e incoerente con le altre pagine | `receipts.css`, `catalog.css` | Rimosso l'override: vale la scala H1 globale in Inter |
| Schede della revisione tagliate a meta' parola sotto i 576 px, scorrimento orizzontale non percepibile su touch | `receipt-detail.css` | Le schede vanno a capo sotto 35.99rem |
| Azioni del footer allineate a destra con larghezze diverse su mobile | `receipt-detail.css` | Pulsanti a tutta larghezza sotto 35.99rem |
| Mercato bloccato: la ricerca restituiva due famiglie con etichetta identica, nessuna selezione automatica e «Mostra prezzi» sempre disabilitato | `market.ts` | Etichette ambigue distinte con base di confronto, stato o prefisso id; la selezione passa da `changeProduct` |
| Smoke del mercato dipendente dalla selezione automatica del risultato unico | `capture-ui-shots.mjs` | Il passo seleziona esplicitamente il primo risultato |
| `paymentKinds` dichiarato due volte dall'auto-merge | `receipt-detail.ts` | Tenuta la mappa X2 piu' ricca |

## Sessione dell'8 dicembre 2026 — riverifica sull'albero corrente

`origin/dev` `bcaa78d`. Dal merge del redesign (`2229267`) sono arrivati circa 22 000 righe di frontend nuovo (rilegatura del punto vendita, filtri insegna, spesa per punto vendita, stati di estrazione fallita) mai passate da una verifica visiva. Controllo statico dei file nuovi: nessun colore cablato, nessun gradiente, nessun serif; usano i token del design system.

| Difetto | Dove | Correzione |
|---|---|---|
| Lo smoke falliva 20/140: i passi `acquisti` e `mercato` attendevano intestazioni («Storico degli acquisti», «Prezzi osservati») che la pagina «Prezzi» non ha piu' dopo X4, e `open()` pretendeva che l'URL finale fosse quello richiesto, impossibile per due rotte di redirect. I due ambiti dei prezzi erano quindi fuori dalla cattura | `capture-ui-shots.mjs` | `open()` accetta la rotta attesa dopo le guardie; i passi riconoscono l'ambito dai propri filtri e la ricerca di mercato usa `bb-product-search` (tipo «Famiglia di prodotto», pulsante «Cerca nel catalogo», select «Risultati») |
| Etichetta del risultato di ricerca troncata a meta' («Pomodori pelati · #4ab4…») proprio dove porta la disambiguazione fra famiglie omonime, perche' la select stava in una colonna da 10,5 rem | `product-search.ts` | La select dei risultati occupa l'intera riga, come «Serie confrontabile» nell'ambito personale |
| «Famiglia di prodotto» troncato nella select «Cerca per» | `product-search.ts` | Il campo occupa due colonne da 64 rem in su |

**Monogramma alle taglie piccole (UI02).** Rasterizzazione delle sorgenti a 16/24/28/32/48 px, ingrandita 8x, nei due temi. `monogram.svg` (tre fessure, tratto 5) e' pulito da 24 px in su e leggibile ai 28 px dell'header; a 16 px le tre fessure si impastano in entrambi i temi. `favicon.svg` e `monogram-micro.svg` (due fessure, tratto 8) restano distinti anche a 16 px. L'app non scende mai sotto i 28 px con la variante a tre fessure e usa `favicon.svg` per l'icona della scheda, quindi non c'e' difetto da correggere. `monogram-micro.svg` non e' referenziato da nessuna parte: resta disponibile se servira' una taglia piu' piccola.

**Non toccato di proposito.** Il verde dei riquadri in `receipts.css` (`#227240`, `#1f7338`) contraddice «niente pannelli verdi» del design system, e il [piano GEO-UX](../execution/GEO-UX-PLAN.md) §2 — approvato e con contratti congelati — ha gia' deciso che «va rimosso o riallineato» insieme alla geometria dei riquadri. Stessa ragione per `#9a3412` cablato nei bordi dei riquadri di `receipt-detail.css` e per il footer sticky che copre l'ultima riga delle anomalie a 375 px: sono dentro il perimetro GEO-UX, non di questa sessione.

**Pulsanti pieni in tema scuro.** Restano arancione scuro con testo bianco invece dell'arancione chiaro della tavola: e' la scelta documentata in `styles.css` (5,2:1 misurato), non un difetto.

Il completamento dei task richiede le evidenze applicabili. UI-G1 resta sospeso.
