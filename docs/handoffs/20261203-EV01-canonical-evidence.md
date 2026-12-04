# Handoff EV01 / WP-A evidenza canonica + lettore JSON / subagente IMPLEMENTAZIONE

- Timestamp UTC: 2026-12-03
- Parent session ID / task packet path: coordinatore epic EV; packet [20261203-EV-packet.md](20261203-EV-packet.md) riga «EV01 WP-A»; design [RECEIPT-EVIDENCE-PLAN](../execution/RECEIPT-EVIDENCE-PLAN.md) §3, §10, §12 WP-A
- Handoff file destination and transfer to coordinator: `C:\source\repos\babbubba\bBasket-evA\docs\handoffs\20261203-EV01-canonical-evidence.md` (canonico nello stesso path dopo integrazione)
- Active lock paths / claimed UTC: nessun lock residuo; file scritti elencati sotto «Modifiche»
- Autore/role: subagente (implementazione EV01)
- Requested / actual model ID and effort: richiesto Sol high / effettivo claude-opus-5-5, effort non esposto
- Escalation / delegation count: nessuna / 0 deleghe (sessione riavviata una volta dal coordinatore; lavoro ripreso dal diff non committato, nessuna perdita)
- Usage metrics: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD: `feature/ev01-canonical-evidence`, worktree `C:\source\repos\babbubba\bBasket-evA`, start `e1eb456`, end `e1eb456` + diff non committato (nessun commit, come da istruzioni)
- Assigned task, R IDs, gate, owner: EV01 / WP-A (R1, chiusura D1/D2 lato evidenza; R9 golden nativo); nessun gate; owner coordinatore
- Stato proposto: REVIEW (DONE candidate dopo verifica coordinatore; vedi «Aperti per il coordinatore»)
- Handoff precedenti consultati: [EV00-contracts](20261203-EV00-contracts.md), [EV-packet](20261203-EV-packet.md)
- Spec/ADR e versione consultate: AGENTS (baseline 3.4), ADR-36 (Accepted), RECEIPT-EVIDENCE-PLAN §1, §3, §10, §12, §13

## Scope e risultato
Obiettivo: rappresentazione canonica dell'evidenza (testo canonico = celle unite, testo del trascrittore conservato come lettura alternativa, conflitti espliciti, cella d'origine di ogni token, box raffinato + raw + qualità, provenienza) persistita in modo additivo nel checkpoint. Non-scope (non toccati): `Assemble`/`Prompt` (WP-B), `Merge` (WP-C), mercato (WP-D), diagnostica (WP-E), schema del contratto `receipt-layout-json-v1` (invariato), TASKBOARD/LATEST.

Criteri:
- D1 chiuso (lettore JSON): righe `TableRow` con `text` = sola descrizione e celle [descrizione, IVA, prezzo] → `Text` canonico = celle unite, token IVA (`rate`) e prezzo (`money`) presenti con `CellIndex` 1 e 2: PASS (`Description_only_text_keeps_price_and_vat_tokens_from_the_cells_with_their_cell_of_origin`).
- D1/D2 lato pipeline: le stesse righe, con risposta oracolo che cita prezzo e IVA, assemblano importi e aliquote, 0 anomalie, layout completo; il prompt v5 mostra `desc | IVA | prezzo` e i token: PASS (`Description_only_rows_now_assemble_with_their_printed_amounts_and_rates`).
- Disaccordo testo/celle registrato come `AiEvidenceConflict` esplicito, mai risolto in silenzio: `TextCellsDisagree` (parole del testo non sottosequenza ordinata delle celle), `AmountOnlyInText` (il testo stampa un importo money assente dalle celle, conteggio per valore con ripetizioni) + `Incomplete = true` sul layout: PASS (test reader e evidence dedicati). Caso H1 (sola descrizione = sottosequenza) → `TranscriberText` conservato, **nessun** conflitto (piano §3).
- Casi coperti: testo con più contenuto delle celle, celle vuote (`[]` / tutte `""` → riga di testo stampata), righe header (`TableHeader` con testo = prima intestazione), ruolo `Text` con celle (ruolo e celle conservati, testo canonico dalle celle), celle con più token (stessa `CellIndex`), cella vuota intermedia (span null): PASS.
- `RawBbox` = box del modello prima del raffinamento (solo righe il cui box cambia, anche snapping parziale): PASS (`A_moved_box_keeps_the_transcriber_box_as_raw_box_and_untouched_lines_keep_none`).
- Provenienza: per riga = provenienza di segmento + `TileIndex`/`MergeOutcome` della riga; senza provenienza di segmento nessuna provenienza inventata: PASS.
- Checkpoint: mapper wire→checkpoint copia `Role, Cells, TranscriberText, RawBbox, Provenance, Conflicts` e `AiReceiptLine.AmountAssociation`; round-trip JSON (`JsonSerializerOptions.Web`, come `ProcessingJobStore`) identico; wire senza campi nuovi → checkpoint con la stessa forma di prima; JSON legacy legge null: PASS.
- Golden nativo `NativeLayoutGolden*` verde **senza rigenerazione**: PASS (7/7; nessun file golden toccato).
- Persistenza end-to-end nel job reale: **INCOMPLETE per ownership** — `Assemble` (WP-B) costruisce ancora `AiReceiptWireFragment` con i soli campi pre-EV; vedi «Aperti».

## Modifiche
`git diff --stat` (8 file modificati, +237/−80) + 1 file nuovo:
- `src/backend/bBasket.Infrastructure/Extraction/ReceiptEvidence.cs`: builder `ReceiptEvidence.Build(AiReceiptLayout, AiEvidenceProvenance?) → ReceiptEvidence?` (null oltre `MaxTokens` = 2000); tokenizer spostato qui dall'assembler **identico** (stessa regex, stesso ordine, stessi ID) come `ReceiptEvidence.Read(text)`; `CellSpansOf`, attribuzione `CellIndex`/`Span` per offset; `TextConflict(transcriberText, canonicalText)`; `EvidenceLine.ToWireFragment(pageIndex, segmentId)`; `EvidenceSpan.Contains`. `CellSpans`, `EvidenceToken.CellIndex`, `EvidenceToken.Span` marcati `[JsonIgnore]` (derivati, «mai persistiti» §3): così l'evidenza nativa serializzata resta byte-identica al golden.
- `.../Extraction/ReceiptReferenceAssembler.cs` (file WP-B, modifica minima): corpo di `Prepare` → `=> ReceiptEvidence.Build(layout, provenance)`; rimossi i membri privati diventati inutilizzati `PrintedToken` (regex), `MaxTokens`, `ReadNumber` (spostati in `ReceiptEvidence`; con `TreatWarningsAsErrors` non potevano restare morti); commento sopra `Prepare` aggiornato. Nessun'altra riga toccata (`Prompt`, `Assemble`, `Resolve`… invariati).
- `.../Extraction/ReceiptLayoutJsonReader.cs`: `ToLine` produce testo canonico dalle celle non vuote (qualsiasi ruolo), `TranscriberText` se il testo del modello differisce, conflitto via `ReceiptEvidence.TextConflict`; riga senza celle non vuote = testo stampato con ruolo `Text`; `Parse` marca `Incomplete` per `AmountOnlyInText` e rifiuta caratteri di controllo anche in `TranscriberText` (come prima sul testo stampato). Schema JSON invariato.
- `.../Extraction/ReceiptBoxRefiner.cs`: `RawBbox = line.RawBbox ?? line.Bbox` sulle righe il cui box cambia.
- `.../Extraction/ReceiptExtractionWireMapper.cs`: copia dei campi additivi frammento e `AmountAssociation` riga.
- Test: nuovo `tests/bBasket.Api.Tests/ReceiptEvidenceTests.cs` (12 test); `ReceiptLayoutJsonTests.cs` (il test «printed text wins» sostituito da `Text_that_disagrees_with_the_cells_is_kept_as_the_transcriber_reading_with_a_conflict`: comportamento cambiato per design); `ReceiptBoxRefinerTests.cs` (+1 test RawBbox); `ReceiptEvidenceContractTests.cs` (test EV00 di provenienza: confronta le righe per contenuto anziché per uguaglianza di record, perché ora ogni riga porta la provenienza e `CellSpans` è una nuova lista).

Nessuna migrazione (campi jsonb additivi), nessun cambio OpenAPI, nessuna dipendenza nuova, nessun segreto, nessun dato reale (fixture inventate: «BOTTEGA DI ESEMPIO», «ARTICOLO ALFA…»).

### Note di interfaccia per gli altri WP
- **WP-B (assembler)**: per persistere i campi nel checkpoint sostituire in `Assemble` la costruzione dei frammenti (oggi `new AiReceiptWireFragment(fragment.Id, geometry.PageIndex, geometry.Id, fragment.Order, fragment.Text, fragment.Bbox, fragment.BoxQuality)`) con `fragment.ToWireFragment(geometry.PageIndex, geometry.Id)`. Effetto atteso sul golden nativo `*.assemble.json`: solo chiavi additive `Role` + `Cells` sui frammenti delle righe di tabella (`Role` è omesso per le righe di testo; provenienza null nel golden perché `Prepare(layout)` senza provenienza). `CitedAmount`/`Resolve` invariati. Per il prompt v6 usare `EvidenceToken.CellIndex`; per i conflitti `EvidenceLine.Conflicts` (`TextCellsDisagree`/`AmountOnlyInText` → `UncoveredAmount` con motivo omonimo, §7). Tokenizer ora `ReceiptEvidence.Read`/`ReceiptEvidence.MaxTokens` (non più membri privati dell'assembler).
- **WP-C (merge)**: `ToSegment` deve convertire anche `RawBbox` in coordinate di segmento (oggi solo `Bbox`), e valorizzare `TileIndex`/`MergeOutcome`/`TileCount`: il builder li riporta nella provenienza di riga.
- **WP-E (diagnostica)**: `CellSpans`/`CellIndex`/`Span` sono `[JsonIgnore]`; un artefatto «evidence» che li voglia deve proiettarli esplicitamente.
- `TranscriberText` e `AlternativeText` sono contenuto stampato privato: solo checkpoint del workspace, mai log.

## Test ed evidenze
| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| `dotnet "C:\Program Files\dotnet\sdk\10.0.403\dotnet.dll" build src/backend/bBasket.Infrastructure -p:NoWarn=NU1507 -p:WarningsNotAsErrors=NU1507` | SDK 10.0.403, Windows | 0 | PASS | 0 avvisi, 0 errori |
| `dotnet ...dotnet.dll test tests/bBasket.Api.Tests --filter "FullyQualifiedName~NativeLayoutGolden\|~ReceiptEvidence\|~ReceiptReferenceAssembler\|~ReceiptLayout\|~ReceiptTranscription\|~ReceiptSemantics\|~AiHarness\|~ReceiptBoxRefiner"` (stessi flag NU1507) | SDK 10.0.403 | 0 | PASS | 152/152 (include ReceiptEvidenceTests 12, ReceiptEvidenceContractTests, ReceiptLayoutJsonTests, ReceiptLayoutReaderTests, ReceiptBoxRefinerTests) |
| `... test --no-build --filter FullyQualifiedName~NativeLayoutGolden` | SDK 10.0.403 | 0 | PASS | 7/7, golden non rigenerato, nessun file in `Extraction/Golden` modificato |
Non eseguiti: `ReceiptExtractionTests`, `ReceiptResolutionTests` e suite completa (DB-backed, Docker Desktop spento: nessun Postgres). Nessuna chiamata AI live: solo fake/sintetico. Matrice H1/H1T (WP-F) non disponibile in questo worktree.

## Blocchi/rischi
- **Scelta reversibile da confermare**: `[JsonIgnore]` sui campi derivati (`CellSpans`, `CellIndex`, `Span`) per tenere il golden nativo byte-identico come richiesto. Alternativa: serializzarli e rigenerare il golden; il diff sarebbe solo additivo (chiavi `CellSpans` sulle righe con celle e `CellIndex`/`Span` sui token), ID/testo/token/prompt invariati.
- Modifica fuori dal corpo di `Prepare` nel file di WP-B: rimozione dei tre membri privati spostati (righe in testa e in coda al file). Possibile conflitto testuale banale al rebase di WP-B.
- Comportamento cambiato per il solo percorso JSON: prima vinceva il testo del modello se diverso dalle celle; ora vincono le celle (come il nativo). Una riga con celle che contengono più di 512 caratteri uniti ora fallisce con `ContextLimit` come nel nativo (prima passava col testo ≤ 512 dello schema).
- Interpretazione: «and back» del brief = round-trip del checkpoint JSON (non esiste un mapper checkpoint→wire nel codice; non ne è stato aggiunto uno).
- `TextCellsDisagree` da solo non marca il layout incompleto (piano §3: solo `AmountOnlyInText`); l'anomalia corrispondente la crea WP-B.
- Workaround ambiente (nessun file del repo toccato): SDK 10.0.403 via `dotnet.dll` esplicito, `NU1507` neutralizzato da riga di comando.

## Ripresa
Prossimo passo: coordinatore verifica il diff, decide su `[JsonIgnore]` (o rigenerazione additiva del golden), committa EV01 su `feature/ev01-canonical-evidence` e integra (ordine A → C → B). WP-B applica `ToWireFragment` in `Assemble` dopo il rebase. Non rifare: tokenizer spostato, builder, lettore JSON, RawBbox, mapper. Checklist: diff reviewed, tests recorded, secrets excluded, handoff persisted, coordinator notified via report finale. Board/LATEST non modificati.
