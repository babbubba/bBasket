# Handoff GEO-amount-integrity / review integrità importi candidato GEO consolidato / subagent

- Timestamp UTC: 2026-12-08 (ripresa serale; prima sessione interrotta dal coordinatore).
- Parent session ID / task packet path: sessione coordinatore GEO; task packet nel messaggio del coordinatore (nessun file).
- Handoff file destination and transfer to coordinator: `docs/handoffs/20261208-GEO-amount-integrity.md` nel worktree `integration-geo-safe` (non committato).
- Active lock paths / claimed UTC: nessuno.
- Autore/role: subagente revisore indipendente.
- Requested / actual model ID and effort: Opus 5.5 (`claude-opus-5-5`), effort non esposto. Routing: review critica di integrità.
- Escalation / delegation count: nessuna escalation; 0 deleghe.
- Usage metrics: NOT AVAILABLE.
- Branch/worktree:
  - candidato `review-int-candidate` (HEAD staccato 2230e62);
  - baseline `review-int-baseline` (f4e4b8c);
  - codice rifiutato `review-int-rejected` (HEAD staccato 201b5f6, creato in questa ripresa);
  - documenti in `integration-geo-safe`.
  - Nessun commit.
- Assigned task: review avversariale di integrità economica del candidato GEO consolidato rispetto alla baseline pre-GEO; ripresa delle tre parti NON ESEGUITE.
- Stato proposto: REVIEW (verdetto consegnato; da accettare da parte del coordinatore).
- Handoff precedenti consultati: versione parziale di questo stesso file; `docs/reviews/20261207-GEO-G1-G2-integrity-review.md`.
- Spec/ADR consultate: AGENTS.md; codice `ReceiptExtractorStage`, `ReceiptPageNormalizer`, `ReceiptExtractionMapper`, `ProcessingJobStore`, `AiBoundingBoxJsonConverter`.

## Scope e risultato

Fuori scope: correzioni al codice prodotto, commit, push, chiamate AI, foto reali.

Verdetto: **MERGEABLE WITH RESIDUALS**. Dettagli in `docs/reviews/20261208-GEO-consolidated-amount-integrity.md`.

Esito per parte:
1. **PASS** — run completo da 60 casi sul candidato. Il percorso derivato coincide con la baseline in 60/60 casi; nessun caso è economicamente peggiore.
   - W1 (fail-closed) in 6 casi.
   - R1 e R2 confermati presenti nel candidato sulle foto ravvicinate (T-*/TL-*).
2. **PASS** — casi registrati (E1–E10, E5*) eseguiti su tre alberi. Candidato e baseline producono output identici.
   - B1–B4, S4 e S1 a 2° sono rimossi dal rollback: falliscono su 201b5f6.
   - Ancora presenti, preesistenti: S1 ≥2,5°, S2, S3 e il nuovo caso **R3** (E7c: 8/8 `Verified` falsi su tutti gli alberi).
   - F2b: il raffinatore impiega più di 10 s su box di altezza 10⁶; non raggiungibile dal provider.
3. **PASS** — test PostgresFact esistenti eseguiti (15/15).
   - Non coprono il rischio economico: nessuna asserzione su righe, importi o duplicati; il cambio d'impostazione è provato solo con una chiamata diretta.
   - Aggiunta la sonda `RetrySettingChangeProbe` (5 scenari): nessun doppio conteggio; le perdite sono segnalate (fail-closed).
   - NON ESEGUITO: due job distinti sulla stessa ricevuta.

## Modifiche

Nessuna al codice prodotto.

File non tracciati di sonda in `tests/bBasket.Api.Tests/IntegrityProbe/` (da rimuovere insieme ai worktree):
- candidato: `GeoProbe*.cs`, `Recorded*.cs`, `RetrySettingChangeProbe.cs`;
- baseline: `GeoProbe*.cs` senza `GeoProbeCandidate.cs`, `Recorded*.cs`;
- rifiutato: `Recorded*.cs`.

In `integration-geo-safe` (non committati):
- report aggiornato: `docs/reviews/20261208-GEO-consolidated-amount-integrity.md`;
- questo handoff;
- in `docs/reviews/20261208-GEO-integrity-probes/`:
  - nuovi: `out-candidate-geo.txt`, `compare-geo.txt`, `compare.py.txt`, `out-recorded-{candidate,baseline,rejected}.txt`, `out-retry-candidate.txt` (hash SHA redatti), `RetrySettingChangeProbe.cs.txt`;
  - aggiornato: `RecordedCasesProbe.cs.txt` (F2b con limite di tempo ed E7c).

## Test ed evidenze

| Comando/ID test | Ambiente | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| `dotnet test … --filter FullyQualifiedName~IntegrityProbe.GeoProbeTests` | candidato 2230e62, PG 18.7 usa e getta | 0 | 60 casi | `out-candidate-geo.txt`, `compare-geo.txt` |
| `python3 -I compare.py` | — | 0 | derivato = baseline 60/60 | `compare-geo.txt` |
| `dotnet test … --filter …RecordedCasesProbe` (primo tentativo) | candidato | appeso >7 min, interrotto; `timeout 150` su F2b → 124 | F2b senza limite | report, parte 2 |
| `dotnet test … --filter FullyQualifiedName~IntegrityProbe.RecordedCasesProbe` | candidato / baseline / rifiutato | 0 / 0 / 0 | 32 test ciascuno | `out-recorded-*.txt` |
| `dotnet test … --filter …RecordedCasesProbe.E7c` | baseline / rifiutato / candidato | 0 / 0 / 0 | 4 test | `out-recorded-*.txt` (righe finali) |
| `dotnet test … --no-build --filter FullyQualifiedName~ReceiptNormalizationFlowTests` | candidato | 0 | 15/15 | report, parte 3 |
| `dotnet test … --filter FullyQualifiedName~IntegrityProbe.RetrySettingChangeProbe` | candidato | 0 | 5 scenari | `out-retry-candidate.txt` |

Tutto con dati sintetici e trascrittore finto o fixture; nessun live.

NON ESEGUITO:
- rielaborazione con due job distinti a impostazione cambiata;
- comportamento di un modello reale.

## Blocchi/rischi

- Residui preesistenti con impatto economico: R1 e R2 (pagine non normalizzate) e R3 (tutte le pagine). Producono `Verified` falsi o doppio conteggio; li intercettano solo la riconciliazione col totale o gli importi orfani.
- W1 aumenta le bozze NeedsReview su ricevute lunghe normalizzate.
- F2b: CPU illimitata nel raffinatore con box enormi; oggi non raggiungibile.
- Processi: ho terminato due miei processi `dotnet test` rimasti appesi della prima sessione (uno su un worktree cancellato). Nessun container altrui toccato.
- Container `bbasket-intrev-pg-20261208` rimosso a fine lavoro.

## Ripresa

Prossimi passi per il coordinatore:
- decidere il merge con i residui;
- aprire task per R3 (non promuovere a `Refined` una regione senza evidenza delimitata su entrambi i lati), R1/R2 sulle pagine non normalizzate e W1 (un segmento di solo piè di pagina non deve marcare incompleta una ricevuta riconciliata);
- valutare un limite di tempo o di dimensione in `ReceiptBoxRefiner`;
- rimuovere i worktree `review-int-*`, incluso `review-int-rejected`.

Da non rifare: i run delle parti 1–3.

Checklist: diff rivisto (solo documenti e sonde), test registrati, nessun segreto né percorso personale negli output, handoff persistito; il coordinatore aggiorna board e LATEST.
