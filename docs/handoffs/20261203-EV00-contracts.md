# Handoff EV00 / EV (ADR-36) / subagente IMPLEMENTAZIONE contratti condivisi

- Timestamp UTC: 2026-12-03
- Parent session ID / task packet path: coordinatore epic EV; packet [20261203-EV-packet.md](20261203-EV-packet.md) riga «EV00 contratti condivisi»; design [RECEIPT-EVIDENCE-PLAN](../execution/RECEIPT-EVIDENCE-PLAN.md) §3, §7, §9, §12 Fase 0
- Handoff file destination and transfer to coordinator (source + canonical path): `C:\source\repos\babbubba\bBasket-evidence\docs\handoffs\20261203-EV00-contracts.md` (canonico nello stesso path dopo integrazione)
- Active lock paths / claimed UTC: nessun lock residuo; file scritti elencati sotto «Modifiche»
- Autore/role: subagente (implementazione EV00)
- Requested / actual model ID and effort: richiesto Sol high / effettivo claude-opus-5-5, effort non esposto
- Escalation / delegation count: nessuna / 0 deleghe
- Usage metrics: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD: `fix/receipt-evidence-amounts`, worktree `C:\source\repos\babbubba\bBasket-evidence`, start `a59d86e`, end `a59d86e` + diff non committato (nessun commit, come da istruzioni)
- Assigned task, R IDs, gate, owner: EV00 contratti condivisi (R1 contratti, seam per R5/R10); nessun gate; owner coordinatore
- Stato proposto: REVIEW (DONE candidate dopo verifica del coordinatore e golden EV06a)
- Handoff precedenti consultati: [20261203-EV00-design.md](20261203-EV00-design.md), [20261202-OR09](20261202-OR09-provider-settings-backend.md) e [OR08](20261202-OR08-liveprep.md) solo per il workaround SDK
- Spec/ADR e versione consultate: AGENTS (baseline 3.4), ADR-36 (Accepted), RECEIPT-EVIDENCE-PLAN (intero, §13 decisioni)

## Scope e risultato
Obiettivo: congelare tipi e seam condivisi su cui lavorano in parallelo WP-A…F, con **zero cambi di comportamento**. Non-scope (non toccati): builder dell'evidenza, lettore JSON, refiner, regole spaziali, fusione tile, policy prezzi, migrazioni, storage/endpoint diagnostica, mapper wire→checkpoint, prompt v6, TASKBOARD/LATEST.

Criteri:
- Campi additivi opzionali in `AiTypes.cs`/`AiReceiptWireTypes.cs`, checkpoint vecchi leggibili: PASS (`Checkpoints_written_before_the_evidence_fields_still_deserialize`).
- Checkpoint senza campi nuovi serializzati identici a prima (campi nuovi omessi se null): PASS (`Checkpoint_records_without_evidence_fields_serialize_exactly_as_before`, elenco proprietà identico al pre-EV).
- Nuovo `Extraction/ReceiptEvidence.cs` solo record, record annidati dell'assembler spostati: PASS.
- Assembler: solo riferimenti ai record spostati + parametro opzionale `provenance` in `Prepare`; nessuna logica cambiata: PASS (diff = sole sostituzioni di tipo; 192 test preesistenti verdi).
- Firma `ReceiptTranscription.ReadAsync` con osservatore opzionale per tile: PASS (risultato identico con/senza osservatore, test dedicato).
- `IExtractionDiagnostics` + no-op registrato di default: PASS (`Extraction_diagnostics_are_disabled_by_default`).
- Percorso nativo byte per byte: PASS per quanto verificabile qui (ID, token e prompt v5 identici con/senza provenienza; nessuna modifica a `Prepare`/`Prompt` oltre ai tipi). Il golden EV06a resta la prova formale: NOT RUN qui (vive in un altro worktree).
- Suite completa con Postgres: NOT RUN (Docker non attivo su questa macchina; vedi sotto).

## Modifiche
`git diff --stat` (7 file modificati, +155/−42) + 3 file nuovi:
- `src/backend/bBasket.Infrastructure/Ai/AiTypes.cs`: campi additivi su `AiReceiptFragment`, `AiReceiptLine`, `AiLayoutLine`, `AiReceiptLayout`; nuovi tipi/costanti (elenco sotto).
- `src/backend/bBasket.Infrastructure/Ai/AiReceiptWireTypes.cs`: campi additivi su `AiReceiptWireFragment`, `AiReceiptWireLine`.
- `src/backend/bBasket.Infrastructure/Extraction/ReceiptEvidence.cs` (nuovo): record dell'evidenza canonica.
- `src/backend/bBasket.Infrastructure/Extraction/ReceiptReferenceAssembler.cs`: rimossi i record annidati `Fragment/Token/Evidence`, riferimenti ai nuovi tipi, `Prepare(layout, provenance = null)`.
- `src/backend/bBasket.Infrastructure/Extraction/ReceiptExtractionTiles.cs`: `ReceiptTranscription.ReadAsync(..., CancellationToken ct, Action<int, AiReceiptLayout, AiReceiptLayout>? observeTile = null)`; invocato per ogni tile letta (indice 0 se non tassellato) con layout parsed e refined.
- `src/backend/bBasket.Infrastructure/Extraction/ReceiptExtractorStage.cs`: `TranscriberContractAsync` restituisce anche il provider; `HarnessReceiptExtractor` passa a `Prepare` la provenienza di segmento (contratto, provider, `TileCount` del layout); registrazione `TryAddSingleton<IExtractionDiagnostics>(DisabledExtractionDiagnostics.Instance)` in `AddReceiptExtraction`.
- `src/backend/bBasket.Infrastructure/Diagnostics/ExtractionDiagnostics.cs` (nuovo): seam diagnostica.
- `tests/bBasket.Api.Tests/ReceiptReferenceAssemblerTests.cs` (2 righe) e `ReceiptSemanticsTests.cs` (1 riga): solo rinomina di tipo `ReceiptReferenceAssembler.Evidence` → `ReceiptEvidence`.
- `tests/bBasket.Api.Tests/ReceiptEvidenceContractTests.cs` (nuovo): 6 test di contratto/compatibilità, dati sintetici.

Nessuna migrazione, nessun cambio OpenAPI (il checkpoint non è esposto dall'API), nessuna dipendenza nuova, nessun segreto o dato reale.

### Contratto congelato per i WP (tipi e campi pubblici da usare)
Namespace `bBasket.Infrastructure.Ai` (`AiTypes.cs`):
- `AiReceiptFragment(..., string? BoxQuality = null, string? Role = null, IReadOnlyList<string>? Cells = null, string? TranscriberText = null, AiBoundingBox? RawBbox = null, AiEvidenceProvenance? Provenance = null, IReadOnlyList<AiEvidenceConflict>? Conflicts = null)` — nuovi campi `[JsonIgnore(WhenWritingNull)]`; `Role` = nome `AiLayoutRole`.
- `AiReceiptLine(..., IReadOnlyList<string>? AnnotationFragmentIds = null, string? AmountAssociation = null)` — nome `AiAmountAssociation`, null = non valutato, omesso se null.
- `AiLayoutLine(Text, Bbox, Quality, Role, Cells, string? TranscriberText = null, AiBoundingBox? RawBbox = null, IReadOnlyList<AiEvidenceConflict>? Conflicts = null, int? TileIndex = null, AiMergeOutcome? MergeOutcome = null)`.
- `AiReceiptLayout(Lines, Incomplete, int? TileCount = null)`.
- `enum AiAmountAssociation { NotAssessed, Verified, Unverified, Conflict }` (persistito per nome; `Manual` è del dominio, WP-D).
- `enum AiMergeOutcome { Single, CutKept, FusedFuller, ConflictKept }`.
- `record AiEvidenceProvenance(string TranscriberContract, string? Provider = null, int? TileIndex = null, int? TileCount = null, string? MergeOutcome = null)` (stringhe = nomi enum; null omessi).
- `record AiEvidenceConflict(string Code, string? AlternativeText = null)`; `AiEvidenceConflictCodes`: `TextCellsDisagree`, `AmountOnlyInText`, `TileReadDisagreement`, `TileEconomicDisagreement`, `TileRowDuplicated`.
- `ReceiptAnomalyCodes` + `AmountAssociationConflict`, `TileMergeConflict`.
- `ReceiptAnomalyReasons`: `EconomicRowAsNote`, `SpatialConflict`, `TextCellsDisagree`, `AmountOnlyInText` (il motivo esistente `AmountOnAnnotationRow` resta letterale nell'assembler).
- `ReceiptExtractionWarnings`: `AmountAssociationUnverified`, `AmountFromVisualRow`, `TotalFromAdjacentRow`, `TileReadDisagreement`.

Namespace `bBasket.Infrastructure.Ai` (`AiReceiptWireTypes.cs`, internal): `AiReceiptWireFragment` + `Role, Cells, TranscriberText, RawBbox, Provenance, Conflicts`; `AiReceiptWireLine` + `AmountAssociation` (stessi tipi del checkpoint). La copia wire→checkpoint in `ReceiptExtractionWireMapper` **non** è fatta (WP-A per i frammenti; `AmountAssociation` della riga: WP-A o WP-B, da assegnare dal coordinatore perché il mapper è di WP-A).

Namespace `bBasket.Infrastructure.Extraction` (`ReceiptEvidence.cs`, internal):
- `readonly record struct EvidenceSpan(int Start, int Length)`.
- `EvidenceLine(string Id, int Order, string Text, AiBoundingBox? Bbox, string BoxQuality = "Detected", AiLayoutRole Role = Text, IReadOnlyList<string>? Cells = null, IReadOnlyList<EvidenceSpan?>? CellSpans = null, string? TranscriberText = null, AiBoundingBox? RawBbox = null, AiEvidenceProvenance? Provenance = null, IReadOnlyList<AiEvidenceConflict>? Conflicts = null)` — sostituisce `ReceiptReferenceAssembler.Fragment` (stessi nomi di proprietà preesistenti: `Bbox`, non `Box`).
- `EvidenceToken(string Id, string FragmentId, string Printed, string Form, decimal? Value, int? CellIndex = null, EvidenceSpan? Span = null)` — sostituisce `Token`; `FragmentId` è il `LineId` del piano.
- `ReceiptEvidence(IReadOnlyDictionary<string, EvidenceLine> Fragments, IReadOnlyDictionary<string, EvidenceToken> Tokens, bool LayoutIncomplete, AiEvidenceProvenance? Provenance = null)` — sostituisce `Evidence`. WP-A aggiunge il builder come membro statico `ReceiptEvidence.Build(AiReceiptLayout, AiEvidenceProvenance?) → ReceiptEvidence?` nello stesso file.
- `ReceiptReferenceAssembler.Prepare(AiReceiptLayout layout, AiEvidenceProvenance? provenance = null)`.
- `ReceiptTranscription.ReadAsync(AiImage, ReceiptTranscriptionOptions, Func<…> read, CancellationToken ct, Action<int, AiReceiptLayout, AiReceiptLayout>? observeTile = null)` — (indice tile, parsed, refined) in coordinate di tile.

Namespace `bBasket.Infrastructure.Diagnostics` (`ExtractionDiagnostics.cs`, public):
- `ExtractionDiagnosticScope(Guid WorkspaceId, Guid JobId, Guid DraftId, int Attempt, int PageIndex, int SegmentIndex, int? TileIndex = null)`.
- `ExtractionDiagnosticStages`: `tile-image`, `pin`, `transcriber-raw`, `layout-parsed`, `layout-refined`, `layout-merged`, `evidence`, `interpreter-prompt`, `interpreter-raw`, `spatial-outcomes`, `assembled`, `ledger`, `anomalies`.
- `IExtractionDiagnostics { bool Enabled; ValueTask CaptureAsync(ExtractionDiagnosticScope, string stage, object content, CancellationToken) }`; `DisabledExtractionDiagnostics.Instance` registrato con `TryAddSingleton`: WP-E registra la propria implementazione **prima** di `AddReceiptExtraction` oppure con `Replace`.

## Test ed evidenze
| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| baseline prima delle modifiche: `dotnet test tests\bBasket.Api.Tests --filter "FullyQualifiedName~ReceiptReferenceAssembler\|~ReceiptSemantics\|~ReceiptLayout\|~ReceiptTranscription\|~ReceiptBoxRefiner\|~AiHarness\|~ReceiptLedger\|~ReceiptLineText\|~ReceiptTranscriptCheckpoint" -p:NoWarn=NU1507` (eseguito da cartella scratch fuori repo) | SDK 10.0.403, Windows | 0 | PASS | 192/192 |
| `dotnet build src\backend\bBasket.sln -p:NoWarn=NU1507` | SDK 10.0.403 | 0 | PASS | 0 avvisi, 0 errori |
| stesso filtro + `\|FullyQualifiedName~ReceiptEvidenceContract` | SDK 10.0.403 | 0 | PASS | 198/198 (192 preesistenti + 6 nuovi) |
Test DB-backed (`ReceiptExtractionTests`, `ReceiptExtractionBudgetTests`, `ReceiptPublicationTests`, suite completa): NOT RUN, Docker Desktop non attivo (nessun Postgres effimero disponibile) e istruzione di non eseguire la suite DB completa in concorrenza. Golden nativo EV06a: NOT RUN (altro worktree). Nessuna chiamata AI live, solo fake/sintetico.

## Blocchi/rischi
- Workaround ambiente (nessun file del repo modificato): `global.json` chiede SDK 10.0.404, installato 10.0.403 → comandi lanciati da una cartella fuori repo (scratchpad di sessione), come in OR08/OR09; `NU1507` neutralizzato con `-p:NoWarn=NU1507 -p:WarningsNotAsErrors=NU1507`.
- **Integrazione con EV06a (golden):** se i test golden scritti su `ead6832` nominano esplicitamente `ReceiptReferenceAssembler.Evidence/Fragment/Token`, al rebase vanno rinominati in `ReceiptEvidence`/`EvidenceLine`/`EvidenceToken` (i nomi delle proprietà sono invariati; con `var` compila senza modifiche). Il golden deve risultare identico.
- Ownership toccata fuori dalla riga stretta del packet, motivata: `ReceiptExtractorStage.cs` (WP-E) per passare la provenienza di segmento e registrare il no-op — altrimenti nessun WP possedeva il punto di chiamata di `Prepare`; due test esistenti (WP-B) solo per la rinomina di tipo.
- `RawBbox` su `AiLayoutLine` è nelle stesse coordinate di `Bbox`: `ReceiptTranscription.Merge`/`ToSegment` (WP-C) deve convertirlo in coordinate di segmento come `Bbox`; `Merge` oggi non valorizza `TileIndex`, `MergeOutcome`, `TileCount` (WP-C).
- Il campo `AlternativeText` dei conflitti e `TranscriberText` sono contenuto stampato privato: persistiti solo nel checkpoint del workspace, mai nei log.
- Record con nuovi campi lista (`Cells`, `Conflicts`): l'uguaglianza dei record resta per riferimento sulle liste (come già per `Cells`).

## Ripresa
Prossimo passo: il coordinatore verifica il diff, esegue la suite completa con Postgres effimero e il golden EV06a, committa EV00 su `fix/receipt-evidence-amounts`, poi avvia WP-A…F da quello SHA. Non rifare: spostamento dei record, campi additivi, seam. Checklist: diff reviewed, tests recorded, secrets excluded, handoff persisted, coordinator notified via report finale. Board/LATEST non modificati.
