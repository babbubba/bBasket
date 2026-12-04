# EV — review architetturale (read-only) su `ead6832..57bbcb6` (+ verifica WP-E su `2de1bf2`)

Verdetto: **APPROVE WITH CHANGES** (persistito dal coordinatore; il revisore era read-only).
Test: filtro `AmountMatrix|NativeLayoutGolden|ReceiptSpatial|ReceiptEvidence|ReceiptTranscription|PricePublicationPolicy` → exit 0, 183 superati, 1 skip. Test DB non eseguiti (Docker spento).

## Domanda specifica: `multi_line_item` nativo
- Refined (box reali del refiner, con spazio tra le righe): articolo multiriga **Verified** per impilamento.
- Estimated (regioni native contigue): **sempre Unverified**; Detected contigue: Unverified (disuguaglianza stretta).
- Impatto: righe "qty x prezzo unitario" e articoli a peso quando il refiner fallisce escono dal mercato fino ad attestazione. Coperto formalmente da D2 ma ADR-36 §7 dichiara il nativo invariato: da esplicitare al committente.

## Major
- **M1** Calibrazione `spatial-v1` (`ReceiptSpatialRules.cs:23-25, 62-72`): con tolleranze sommate per box, "stessa riga" è quasi indimostrabile per Detected (serve allineamento perfetto) e impossibile per Estimated; `RowAmount`/`AmountFromVisualRow`/recupero Totale non scattano. Test con box idealizzate. Correzione: tolleranza come offset relativo o Detected ≤ 0,10-0,15; test con altezze/offset ±10%, righe contigue o sovrapposte.
- **M2** Golden nativo non rappresentativo (`NativeLayoutGoldenTests.cs:41`): senza provenance né refiner. Aggiungere caso Refined a passo realistico e golden con refiner.
- **M3** Limite 32 KiB del prompt non gestito: `MaxPromptBytes` morto, l'harness restituisce `InvalidInput` invece di `ContextLimit`, lo stage non controlla. Contare i byte UTF-8 nello stage → `ContextLimit` prima del dispatch, costante unica, `Prompt(evidence, contract.Version)`. Prerequisito di D3.
- **M4** Conflitti di lettura economici non declassano `AmountAssociation` (`ReceiptReferenceAssembler.cs:514-531`): con eccezione autorizzata una riga `Verified` con importo conteso passa eligibility-v2. Massimo `Unverified`.

## Minor
m1 tokenizzazione monetaria duplicata in `ReceiptExtractionTiles` (usare `ReceiptEvidence.Read`); m2 regola "riga visiva" duplicata (`SameVisualRow` vs `ReceiptSpatialRules.Nominal`); m3 versione della regola spaziale non registrata; m4 righe di un frammento senza box `Unverified` contro piano §5 (decisione esplicita); m5 `TextCellsDisagree` senza differenze di importo → anomalia `UncoveredAmount` (dovrebbe essere warning o normalizzazione); m6 provenance di segmento ripetuta per frammento; m7 accoppiamento tile per sola posizione senza test di disallineamento.

## Nit
`AiMergeOutcome.Single` documentato in modo impreciso; `Prompt`/`PromptV6` duplicano i record; commento superato `:24-26`; `LineAmountAssociation` in `PricePublicationPolicy.cs`; testo canonico oltre `MaxLineLength` 512 → `ContextLimit` dell'intero segmento.

## Verifiche positive
Evidenza canonica additiva e retrocompatibile; nessuna euristica per insegna; testo del modello mai riscritto; semantica a tre valori corretta; fusione tile senza doppio conteggio; prompt v5 e golden prompt byte-identici; v6 non default.
