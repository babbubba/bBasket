# Review avversariale di integrità — GEO-G1/G2 (`31af3dc..feature/geo-rows`)

- Data: 2026-12-07
- Revisore: subagente indipendente in sola lettura (claude-fable-5-2, effort high); testo riassunto dal coordinatore
- Metodo:
  - probe su immagini sintetiche, eseguiti su copie di dev@92f774e e di 31af3dc;
  - sonde in `scratchpad/geo-g1g2-adversarial-review/` (`AdversarialProbe.cs`, `probe-dev.txt`), fuori dal repository.

## Verdetto

**G1 (raffinatore `spatial-v3`) e l'unione per sequenza di G2 non sono rilasciabili così.**
- Quattro modi riproducibili producono `Refined` sulla riga stampata vicina; due finiscono in un importo `Verified` falso.
- L'unione per sequenza perde una riga in silenzio, cosa che il codice precedente non fa.
- Il taglio dei tile di G2 è rilasciabile dopo l'aggiunta di un fallback.
- Gli 80 test esistenti passano, quindi oggi nessuno di questi casi viene intercettato.

## Bloccanti

**B1 — Bordi della regione considerati affidabili entro ±0,5 passo.**
- Problema: un riquadro spostato di 0,55–0,6 passo, con una riga stampata subito sotto (o sopra), sposta tutta la tabella di una riga e la marca `Refined`.
- Effetto: con la colonna descrizioni spostata, DESC k risulta `Verified` con l'importo di k+1.
- È stata rimossa la guardia del vecchio spostamento massimo e invertito il suo test.
- Correzione:
  - candidati fino a ±1,5 passo oltre i bordi, con lo stesso costo di salto;
  - `Refined` solo per sequenze di righe delimitate su entrambi i lati, altrimenti si ripristina la guardia.

**B2 — Lo sconto del dettaglio quantità decide sul solo testo chi possiede una riga in più.**
- Problema: un dettaglio letto sulla stessa riga dell'articolo, oppure come riga a sé quando un'altra riga non è stata letta, sposta le righe successive, tutte `Refined`.
- Inoltre la regex riconosce anche nomi come «3X0,33».
- Correzione:
  - sconto solo se la seconda riga è fisicamente di dettaglio (senza inchiostro nella colonna importi) e la riga letta contiene parole descrittive;
  - mai su una riga che è solo il dettaglio;
  - un conflitto di conteggio risolto da un solo indizio testuale resta `Estimated`.

**B3 — Una riga non rilevata in una regione che tocca il bordo del tile sposta le righe, `Refined`.**
- Il caso di una riga con un solo carattere non rilevata è stato riprodotto con un font reale a 16 px.
- Correzione:
  - la mancanza al bordo è credibile solo con evidenza fisica di riga tagliata (inchiostro sul bordo);
  - un vuoto di un passo fra candidati va trattato come possibile riga non rilevata.

**B4 — L'unione per sequenza fonde righe vicine uguali o simili quando i riquadri sono stimati.**
- Sei «ACQUA 0,50» diventano 5 righe, senza conflitto e senza `Incomplete`.
- Righe simili danno falsi `TileReadDisagreement`.
- Correzione:
  - il numero di coppie non deve prevalere sulla posizione quando i testi non discriminano;
  - nessun bonus per le voci fuori dalla sovrapposizione stretta;
  - con uno spostamento di ±1 entro il margine si accoppia per posizione, oppure non si fonde e si marca incompleto.

## Da correggere

| ID | Problema | Correzione |
|---|---|---|
| S1 | Pagina inclinata con due colonne raffinate in modo indipendente: a 2° compare un `Verified` nuovo (DESC k+1 con PRICE k). | Condizionare `Refined` a tan(angolo) × larghezza, oppure raffinare le pagine inclinate solo dopo la normalizzazione di G4. |
| S2 | Nessuna esclusività fra gruppi sovrapposti. | Ogni riga stampata ha un solo proprietario; in caso di contesa restano stimate. |
| S3 | Riquadri stimati a riga singola (JSON cloud) agganciati alla sola posizione. | Spostare senza promuovere, oppure richiedere una riga isolata. |
| S4 | Una lettura discordante della stessa riga ora diventa un duplicato invece di `TileEconomicDisagreement`. | Ripristinare il conflitto. |
| S5 | Rilevatore: riga a doppia altezza divisa in due con confidenza 0,40; conteggi uguali presi come prova; righe in ombra scartate. | Correggere il rilevatore. |
| S6 | `ReceiptTileCuts.Place` senza fallback; costo di 1,6–2,1 s per 2400². | Catturare l'eccezione e usare `fixed:error`; valutare il rilevamento a mezza risoluzione. |
| S7 | I test non discriminano la regola di integrità (gli indizi concordano sempre con la verità; esenzione `amount == description + 1`; test delle bande fuse indebolito). | Rendere i test discriminanti. |

## Minori

| Problema | Dove |
|---|---|
| La traccia scrive `gap` anche su righe non rilevate. | `ReceiptExtractionTiles.cs:192-195` |
| La documentazione di `AiTilingTrace` è incompleta. | `Ai/AiTypes.cs:362-366` |
| `Refined` sopravvive al rettangolo racchiudente di G4: nessun effetto sull'attestazione, ma la precisione mostrata è sovrastimata. | `Imaging/NormalizedSegmentMapper.cs:94-98` |
| La documentazione di `Align` non corrisponde al codice. | `ReceiptExtractionTiles.cs:506-509`, `:551` |
| Sovrapposizione minima espressa in pixel invece che in righe. | — |

## Tenuto

- Con ambiguità omogenea si resta `Estimated`.
- Il margine di unicità confronta soluzioni davvero diverse.
- Le soglie si applicano a ogni riga coperta.
- Il rilevatore è deterministico.
- Il fallback scatta sulle eccezioni del raffinatore.
