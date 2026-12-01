# G4 — smoke live prezzi, mercato e spesa

Data: 2026-12-01. Codice: `dev` con fix `fd19fff`. Stack Docker isolato HTTPS + PostgreSQL costruito dal codice integrato, account sintetici (owner, curatore, peer in workspace distinto). Nessuna chiamata AI: scontrini creati dal percorso manuale deterministico (`POST /receipts` + conferma). Script, testi di pagina e screenshot restano nella directory privata fuori dal repository.

## Scenario
Il curatore crea catena, negozio e due prodotti Verified: un conservato con formato 400 g netto / 300 g sgocciolato (1 pz a 3,00 EUR) e un prodotto sfuso a peso (0,5 kg a 3,00 €/kg = 1,50 EUR). L'owner conferma due scontrini con consenso prezzi inizialmente spento.

| Passo | Esito | Verifica |
|---|---|---|
| 1 seed | PASS | 2 scontrini confermati, prodotti e formato Verified |
| 2 consenso OFF | PASS | `/spesa`: dovuto dichiarato, dovuto calcolato, pagamenti registrati e copertura distinti (+2 scontrini, +4,50); `/acquisti`: 7,50 €/kg netto, 10,00 €/kg sgocciolato, 3,00 €/confezione, 3,00 €/kg sfuso; peer: 0 osservazioni di mercato (UI e API) |
| 3 autorizzazione da Impostazioni «Prezzi osservati» | PASS | peer vede 1 osservazione per prodotto (7,50 €/kg netto, 3,00 €/kg) con solo il numero di osservazioni; nessun conteggio utenti, workspace, scontrino, fonte, attore o email nella UI e nel JSON; fonti owner Published; due autorizzazioni ripetute non duplicano |
| 4 revoca | PASS | mercato del peer torna a 0; storico prezzi personali e riepilogo spesa dell'owner identici prima/dopo; fonti PendingAuthorization; seconda revoca no-op |
| 5 layout | PASS | `/spesa`, `/acquisti`, `/mercato`, `/impostazioni` a 375 px chiaro/scuro e 1280 px chiaro: nessun overflow orizzontale, palette scura applicata solo nei casi scuri |
| Deep link e date | PASS | caricamento diretto di `/spesa`, `/acquisti`, `/mercato` = 200; data 2026-11-30 mostrata 30/11/2026 con browser Europe/Rome |

Tempo totale del run finale circa 13 s.

## Difetti trovati e corretti (`fd19fff`)
1. Caricamento diretto o refresh di `/spesa`, `/acquisti`, `/mercato` → 404 dell'edge nginx (route mancanti nell'allowlist SPA; stesso elenco incompleto nello smoke Compose).
2. Campi solo data (`format: date`) formattati con fuso UTC: mostrati un giorno prima nei browser a est di UTC (prezzi personali, mercato, lista scontrini, curatela).
Frontend typecheck, lint e build OK dopo la correzione.

## Copertura G4 da test automatici
Backfill/relink esplicito delle fonti storiche pending, condivisione a B, fonti personali nascoste, retry senza duplicati, revoca che ritira una volta e gara pubblicazione/revoca: `MarketPriceTests` (T28/T29). Totali distinti dai pagamenti con pagamenti multipli e copertura parziale: `SpendingSummaryTests`. Il percorso manuale non registra pagamenti, quindi lo split tender non è stato osservato live.
