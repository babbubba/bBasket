# Handoff M2-OCR / T18 / coordinatore

- Timestamp UTC: 2026-11-30T23:40Z (chiusura sessione Claude subentrata a Codex).
- Parent session ID / task packet path: M2-OCR, [T18](../execution/tasks/M2.md#t18).
- Handoff file destination: questo file, worktree `bBasket-t18`.
- Active lock paths / claimed UTC: rilasciati.
- Autore/role: coordinatore (Claude, subentrato a Codex). Nessun subagente.
- Requested / actual model ID and effort: claude-opus-5-5 / Unknown.
- Escalation / delegation count: 0.
- Usage metrics: NOT AVAILABLE.
- Branch/worktree, start HEAD, end HEAD: `codex/t18-live`, start `b5e73e4` (modifiche Codex non committate preservate), end nel commit di chiusura T18.
- Assigned task, R IDs, gate, owner: T18, R-02/R-04/R-08/R-11/R-12, G2, coordinatore.
- Stato proposto: DONE.
- Handoff precedenti consultati: [OCR](20261130-T18-ocr-coordinator.md), [R2](20261130-T18-r2-coordinator.md), [codex](20261130-2007Z-T18-codex-coordinator.md).
- Spec/ADR consultate: 04, 05, 08 (baseline 3.4).

## Scope e risultato

Ripresa degli spike Codex (RapidOcrNet, layout LFM, semantica Qwen con candidati) e promozione della pipeline più semplice provata: trascrizione LFM con layout nativo, interpretazione Qwen per riferimenti, ricostruzione deterministica .NET. Il riferimento respinto dal validatore era `VatTotal` sullo stesso token del totale (cause e correzioni in [evidenza](../evidence/20261201-T18-live-two-stage.md)). RapidOcrNet/PP-OCRv6 resta spike non adottato: la Small ha perso un segno negativo con confidence 0,999 e LFM fornisce già testo e coordinate.

Accettazione T18:
- Live vision + revisione + correzione + conferma PWA su HTTPS autenticato, desktop e mobile: PASS (WE COFFEE, supermercato R3).
- Ledger canonico e revisione stabile: PASS (Reconciled, dovuto = totale stampato).
- Decisione duplicato: PASS (stessa foto → candidato, conferma bloccata, *DiscardDuplicate*).
- Storico personale: PASS (UI e API).
- Retry/idempotenza: PASS su test .NET e smoke fake. Provider manuale/fake: smoke Compose PASS.

## Modifiche

- `Ai/AiTypes.cs`, `AiContracts.cs`, `AiHarness.cs`, `AiProviders.cs`: specialista `ReceiptTranscriber`; contratti in testo semplice con parser deterministico; `receipt-interpret-v2` sostituisce `receipt-extract-v1` (schema rimosso). Il fake restituisce una riga sintetica senza claim economici.
- `Extraction/ReceiptLayoutReader.cs`, `ReceiptReferenceAssembler.cs` (nuovi); `ReceiptExtractorStage.cs`: due chiamate per segmento con `IReceiptExtractor.CallsPerSegment`.
- `ReceiptExtractionMapper.cs`, `ReceiptExtractionWireMapper.cs`: meno finale; contanti da consegnato − resto; avvisi dell'assemblatore in revisione.
- `AiConfigurationStore.cs`: un job AI richiede trascrittore e interprete configurati.
- `Api/Receipts/ReceiptDraftLines.cs`: descrizione su una riga; la modifica righe conserva le rettifiche stampate standalone.
- PWA: etichetta `DroppedReference`. Smoke live: modalità `--auto` (correzione, attestazione, conferma o decisione duplicato).
- Spike Codex `spikes/ReceiptOcr`, `spikes/m2/t18-ocr-semantic` versionati senza dati privati.
- Per lo stack live serve una seconda voce di allowlist `Ai__Sparky__Models__1__*` (LFM, `ReceiptTranscriber`, `StructuredOutput=false`) e la selezione dei cinque specialisti dal pannello admin.

## Test ed evidenze

| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| `dotnet test tests/bBasket.Api.Tests` (restore locked, source nuget.org, da directory esterna) | SDK 10.0.403, PostgreSQL 18.7 isolato, DB fresco | 0 | 83/83 | — |
| `npm run lint` / `typecheck` / `api:check` | node 26 | 0 | PASS | — |
| `tests/smoke/Invoke-ComposeSmoke.ps1 -Port 58462` | Compose, provider fake | 0 | PASS | — |
| `receipt-live.mjs --auto` WE COFFEE desktop/mobile, duplicato, R3, R2 | Compose isolato + Sparky | 0/0/0/0/1 | R2 registrato come limite | [evidenza](../evidence/20261201-T18-live-two-stage.md) |

Non eseguiti: CI remota prima del push; dispositivo fisico.

## Blocchi/rischi

Limiti in evidenza: omissioni LFM su scontrini lunghi, pagamenti multipli, valuta non stampata. Il budget job resta di 8 chiamate (4 segmenti). Il test di configurazione AI richiede un DB fresco a ogni esecuzione: la CI lo garantisce, un DB riutilizzato in locale no.

## Ripresa

M3: T19 (retailer) e T20 (catalogo/tassonomia) in parallelo dopo G2, con migrazioni EF serializzate.
