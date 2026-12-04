# Handoff f5065add / EV03 / subagent

- Timestamp UTC: 2026-12-03
- Parent session ID / task packet path: coordinator EV; docs/handoffs/20261203-EV-packet.md (riga EV03)
- Handoff file destination: docs/handoffs/20261203-EV03-tile-merge.md (worktree bBasket-evC)
- Active lock paths / claimed UTC: ReceiptExtractionTiles.cs, ReceiptTranscriptionTests.cs
- Autore/role: subagent
- Requested / actual model ID and effort: claude-sonnet-5-5, effort Unknown
- Branch/worktree, start HEAD, end HEAD: feature/ev03-tile-merge, e1eb456, uncommitted diff
- Assigned task: EV03 / WP-C tile merge, piano §7, difetto D6
- Stato proposto: REVIEW (un golden da rigenerare: vedi sotto)
- Spec/ADR consultate: ADR-36, RECEIPT-EVIDENCE-PLAN §7 e §13

## Scope e risultato
Corretto D6 in `ReceiptTranscription.Merge`. Due letture discordanti della stessa riga fisica nell'overlap (centri entro 1/2 altezza minima, ruolo non piu' condizione di accoppiamento) producono sempre UNA riga:
- una sola tenuta dal taglio: tenuta, conflitto `TileReadDisagreement` (testo alternativo = altra lettura); `TileEconomicDisagreement` se i token money (`\d+[.,]\d{2}`, normalizzati) differiscono;
- entrambe tenute (`TileRowDuplicated`) o entrambe scartate (H5D0, `TileReadDisagreement`): sopravvive la lettura il cui centro e' piu' lontano dal bordo della propria tile (tile superiore a parita'); conflitto registrato;
- layout `Incomplete` quando il conflitto e' economico o il taglio non poteva decidere (entrambe tenute/scartate); NON incompleto per discordanza non economica decisa dal taglio (come da piano);
- letture uguali: `CutKept`; lettura strettamente piu' completa: `FusedFuller` (comportamento invariato, richiede stesso ruolo); ruolo diverso = discordante;
- extra (nello spirito "mai perdere una riga"): lettura nell'overlap scartata dal taglio che nessuna lettura dell'altra tile sovrappone verticalmente viene tenuta e il layout marcato incompleto (prima perdita silenziosa).
Metadati: `TileIndex` (tile che ha fornito la riga), `MergeOutcome` (Single/CutKept/FusedFuller/ConflictKept), `AiReceiptLayout.TileCount`, `RawBbox` convertito in coordinate segmento con la stessa formula di `Bbox`. Funziona per N tile (ogni taglio e' risolto indipendentemente).

## Modifiche
- src/backend/bBasket.Infrastructure/Extraction/ReceiptExtractionTiles.cs: `Entry` (tile, outcome, conflitti, profondita'), `Merge`, nuovo `ResolveDiscordant`, `MoneyTokens`, `Finish`, `ToSegment` (RawBbox, indice tile); la classe diventa `partial` per il GeneratedRegex.
- tests/bBasket.Api.Tests/ReceiptTranscriptionTests.cs: aggiunti 6 test (dedup coerente con provenienza, riga interna intatta + RawBbox, discordanti su lati opposti, entrambe scartate H5D0, taglio decide, riga non vista dall'altra tile, tre tile); esistenti invariati.

## Test ed evidenze
| Comando | Ambiente | Exit | Esito |
|---|---|---|---|
| dotnet test tests/bBasket.Api.Tests --filter NativeLayoutGolden\|ReceiptEvidence\|ReceiptReferenceAssembler\|ReceiptLayout\|ReceiptTranscription\|ReceiptSemantics\|AiHarness (SDK 10.0.403, NoWarn NU1507) | locale | 1 | 132/133 passati; unico fallito `NativeLayoutGoldenTests.Native_pipeline_matches_the_golden(two_tile_tall)` su `two_tile_tall.layout.json` |
Test DB-backed: non toccati, non eseguiti (Docker spento). Nessuna chiamata live.

## Blocchi/rischi
- DECISIONE COORDINATORE: il golden `two_tile_tall.layout.json` serializza il layout fuso, quindi impostare `TileIndex`, `MergeOutcome` e `TileCount` (richiesti dal brief) lo cambia inevitabilmente. Diff verificato rigenerando in locale e poi ripristinato (`git checkout` dei golden, nessun golden modificato nel mio diff): SOLO aggiunte additive, nessun testo/box/ordine cambiato: per ogni riga `"TileIndex": 0|1` e `"MergeOutcome": "Single"` (15 righe) o `"CutKept"` (2 righe), piu' `"TileCount": 2` in coda al layout. Rigenerare con `BBASKET_REGEN_GOLDEN=1` (solo layout.json cambia; evidence/prompt/answer/assemble restano identici) oppure decidere di non valorizzare i metadati sulle righe coerenti. Il brief vietava la rigenerazione senza fermarsi: lasciato rosso.
- Una riga rescued (lettura nell'overlap non vista dall'altra tile) puo' comparire fuori ordine rispetto a righe della tile successiva con centro vicino (ordine = per tile, poi lettura).
- Pareggio di profondita' al 6o decimale di arrotondamento e' deterministico ma sensibile; i test usano profondita' distinte.

## Note di interfaccia per altri WP
- WP-B (assembler) legge `AiLayoutLine.Conflicts` (codici `TileReadDisagreement`, `TileEconomicDisagreement`, `TileRowDuplicated`, alternativa in `AlternativeText`, contenuto privato) e `layout.Incomplete`; deve emettere `TileMergeConflict`.
- `ReceiptExtractorStage` usa gia' `layout.TileCount` per la provenienza; `TileIndex`/`MergeOutcome` sono sulle righe per la provenienza per riga.

## Ripresa
Coordinatore: decidere/rigenerare il golden two_tile_tall.layout.json, poi commit. Checklist: diff reviewed, tests recorded, secrets excluded (dati sintetici), handoff persisted.

## Addendum: matrice importi, scenario H5D/both "Duplicated" (worktree portato a 8e818ec, fast-forward)
Esito: NON e' un difetto del merge; nessun file modificato.
- Evidenza (dump temporaneo dei layout, poi rimosso): per H5D il merge produce una sola riga TONNO (letta con "1O%", tile 1, `ConflictKept`, 1 conflitto `TileReadDisagreement`, layout non incompleto perche' il refiner riporta i box e il taglio decide) e una sola riga CIOCCOLATO FONDENTE (`Single`). Nessuna riga duplicata nel layout.
- Origine: `OracleInterpreter.Answer` (tests/.../AmountMatrix/OracleInterpreter.cs, ~righe 87-101). Per TONNO il token IVA "10%" non esiste nel suo frammento ("1O%"): `FindToken` lo cerca nel frammento piu' vicino e trova quello di CIOCCOLATO; in modalita' "both" l'evento TONNO cita anche il frammento CIOCCOLATO. L'assembler accetta l'evento con un campo opzionale (IVA) preso da un'altra riga, senza segnalarlo, e `RawText` della riga TONNO contiene cosi' anche il testo di CIOCCOLATO. Il classificatore (`AmountMatrixPipeline.Classify`, riga ~165, `StartsWith` sulle parti di `RawText`) conta quindi 2 eventi "accettati" per CIOCCOLATO.
- Quindi la causa e' il controllo spaziale mancante nell'assembler: `SpatialConflict` (DroppedField, campo opzionale stampato fuori dalla riga del suo evento, piano §5) non e' ancora implementato (`grep` in src: solo la costante in AiTypes.cs). E' lavoro WP-B (EV02). Non e' una riga persa ne' un doppio conteggio economico (importi corretti, ledger Reconciled), ma una citazione di frammento estranea non marcata.
- `pending:` di H5D/both in Expectations.cs NON rimosso (non passa).
- Golden nativo: invariato e verde (la matrice AmountMatrix: 29 passati, 2 ignorati).
