# EV — review di integrità economica (Astra, read-only) su `ead6832..57bbcb6`

Verdetto: **REJECT** (persistito dal coordinatore; il revisore era read-only).

## Blocker
- **B1** Falsi `Verified` con totale che quadra: `ReceiptSpatialRules.cs:98` (`own.Count==0` → `Verified` senza controllare righe estranee) e `:102-107` (estranee = solo righe citate da altri claim; "Stacked" `Verified` anche con `ownRow` incerto e in entrambe le direzioni); `ReceiptReferenceAssembler.cs:745-752` (`others` solo dai `Refs` degli altri claim), `:186` (`repeated` solo con importo null), copertura `:546-554` (frammento testuale non citato scartato in silenzio). Sonde riprodotte: riga descrizione non citata che perde il proprio importo a favore di un'altra (Probe1b), claim con solo importo sulla riga di un altro claim (Probe1), stesso frammento citato da due Item (Probe5), sconto con importo dalla riga di un articolo non citato (Probe4). Correzioni: (a) considerare anche i frammenti non citati; Stacked `Verified` solo senza testo/denaro estraneo sulla riga del token o in mezzo e token non sopra tutte le proprie righe; (b) `own.Count==0` mai `Verified` per righe d'acquisto con solo importo, `Conflict` se la riga è di un altro claim; (c) doppia citazione → anomalia, entrambi `Unverified`; (d) testo non citato sulla riga visiva di un importo accettato → `UncitedRow`.

## Major
- **M1** Conflitti di lettura (`TileEconomicDisagreement`, `TileRowDuplicated`, `TextCellsDisagree`, `AmountOnlyInText`, `TileReadDisagreement`) senza demozione: la riga resta `Verified` (`ReceiptReferenceAssembler.cs:514-531`); `LinkedLine` (`ReceiptExtractionMapper.cs:91-101`) non collega `TileMergeConflict`/`UncoveredAmount` alla riga.
- **M2** `Info` assorbe righe economiche senza i controlli D5 (`ReceiptReferenceAssembler.cs:166-172`): perdita silenziosa a somma zero (preesistente, stessa classe di D5).
- **M3** Gating senza evidenza eseguita: test DB non eseguiti (Docker spento) e senza percorso end-to-end Assemble → checkpoint → mapper → `PriceProjection`.

## Minor / nit
- m1 `AssociationOf` mappa null/`NotAssessed` a fidato: fail-open per checkpoint pre-EV ripresi o percorsi futuri (proposta: evidenza EV con null → `Unverified`).
- m2 associazione non persistita per sconti, pagamenti e Totale; `TotalFromAdjacentRow` solo warning ma ancora la riconciliazione.
- m3 `AmountAssociationConflict` resta `Open` dopo modifica/attestazione (`ReceiptAnomalyReview`).
- m4 transizioni implicite a `Manual` in `AfterOwnerSave`.
- m5 quantità/prezzo unitario `Unverified` non degradano la riga (mitigato dal controllo q×u).
- nit: sorgenti legacy con `rule_version` v1 dopo rivalutazione; `Attested` distinto da `Manual`.

## Controlli superati
Unico writer delle osservazioni (`PriceProjection` via `Decide`), policy `eligibility-v2`, nessuna seconda sorgente al cambio di regola, attestazione workspace-scoped e idempotente, ledger senza doppio conteggio introdotto.

## Test da aggiungere
Le sonde 1, 1b, 3, 4, 5 come regressioni; conflitti di lettura → `Unverified` con anomalia collegata; importo sopra la descrizione con evento precedente scartato; matrice con oracolo che sbaglia (riga saltata, intestazione come articolo, Info che assorbe, doppia citazione), `IsForeign` anche per Totale e pagamento, H5D con `Unverified` sulla riga contesa; test DB end-to-end (ROT → `PendingReview` con `AmountAssociationUnverified`, `Verified` → `Published`); round-trip checkpoint con `AmountAssociation` e caso pre-EV.
