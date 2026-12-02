# UI taskboard — indipendente dal parser

Owner unico coordinatore UI. Aggiornato il 2 dicembre 2026. X2 e X3 sono gia' integrati in `dev` (`cb3b652`). Il ramo UI e' stato riconciliato su `dev` nel worktree `bBasket-ui-integration`, branch `feature/ui-redesign-integ`. [Evidenze e ripresa](UI-HANDOFF.md).

| ID | Stato | Note |
|---|---|---|
| UI01 | DONE | Inter 4.1 + OFL, palette e contrasti. Resa verificata in browser su 5 viewport e due temi. |
| UI02 | REVIEW | Tavola light/dark e asset SVG/PNG/ICO. Monogramma verificato alle dimensioni di login e header; taglie 16/24/32 px non ispezionate singolarmente. |
| UI03 | DONE | Shell desktop/tablet/mobile, sidebar, bottom nav, Account e tema verificati in browser. |
| UI04 | DONE | Componenti `shared/ui` adottati nelle schermate catturate. |
| UI05 | DONE | Panoramica, scontrini e acquisizione verificate in browser. |
| UI06 | DONE | Editor riconciliato con la semantica X3. Split view, quadratura sticky, quattro schede, foto mobile e azioni verificate a 1440/1920/768/390/375 in chiaro e scuro. |
| UI07 | DONE | Spesa, storico e mercato. Il mercato era bloccato: difetto corretto, vedi sotto. |
| UI08 | DONE | Catalogo, proposte, nutrizione, curatela, admin AI, login e impostazioni catturate senza eccedenza orizzontale. |
| UI09 | REVIEW | Fallback shell per le route client integrata (`ngsw-config.json`). Installazione PWA standalone e launcher Android non provati. |
| UI10 | DONE | Smoke sintetico allineato: 140/140 catture PASS, exit 0, nessuna eccedenza orizzontale. |
| UI-STACK | DONE | Stack isolato, seed, catture e stop verificati con bundle del ramo di integrazione e immagine API compatibile. |
| UI-G1 | PENDING | Accettazione visiva del committente; non altera G0–G6. |

## Difetti trovati in browser e corretti in questa sessione

| Difetto | Dove | Correzione |
|---|---|---|
| Titolo pagina in Georgia serif fino a 65 px, contro «H1 28px, niente serif» del design system e incoerente con le altre pagine | `receipts.css`, `catalog.css` | Rimosso l'override: vale la scala H1 globale in Inter |
| Schede della revisione tagliate a meta' parola sotto i 576 px, scorrimento orizzontale non percepibile su touch | `receipt-detail.css` | Le schede vanno a capo sotto 35.99rem |
| Azioni del footer allineate a destra con larghezze diverse su mobile | `receipt-detail.css` | Pulsanti a tutta larghezza sotto 35.99rem |
| Mercato bloccato: la ricerca restituiva due famiglie con etichetta identica, nessuna selezione automatica e «Mostra prezzi» sempre disabilitato | `market.ts` | Etichette ambigue distinte con base di confronto, stato o prefisso id; la selezione passa da `changeProduct` |
| Smoke del mercato dipendente dalla selezione automatica del risultato unico | `capture-ui-shots.mjs` | Il passo seleziona esplicitamente il primo risultato |
| `paymentKinds` dichiarato due volte dall'auto-merge | `receipt-detail.ts` | Tenuta la mappa X2 piu' ricca |

Il completamento dei task richiede le evidenze applicabili. UI-G1 resta sospeso.
