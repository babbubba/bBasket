# Handoff 20261207-B2 / failure-states / subagent

- Timestamp UTC: 2026-12-07
- Parent session ID / task packet path: coordinatore OR-reasoning-robustness, task packet nel prompt di B2 (nessun file)
- Handoff file destination and transfer to coordinator (source + canonical path): docs/handoffs/20261207-B2-failure-states.md (worktree agent-a4f6a906528df9aae)
- Active lock paths / claimed UTC: nessuno
- Autore/role (coordinator/subagent): subagent B2
- Requested / actual model ID and effort (Unknown if not exposed), profile, routing reason: Unknown / Sonnet 5.5, effort non esposto
- Escalation (prior attempts, cause, next model) / delegation count: nessuna / 0
- Usage metrics if exposed: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD (or uncommitted diff): worktree-agent-a4f6a906528df9aae, start 2890fa3 (il worktree partiva da 948cf78: riallineato con `git reset --hard 2890fa3` su working tree pulito, branch proprio), end HEAD = commit di questo lavoro (vedi `git log -1`)
- Assigned task, R IDs, gate, owner: P3 esiti distinti dell'estrazione, P5 anteprima reprocess; owner B2
- Stato proposto (DONE candidate / REVIEW / BLOCKED / INCOMPLETE): DONE candidate
- Handoff precedenti consultati: nessuno
- Spec/ADR e versione consultate: AGENTS.md (baseline 3.4); ADR-36 solo per il ruolo dei segmenti/diagnostica (lettura del codice)

## Scope e risultato

Obiettivo: un'estrazione che non legge nessun segmento non deve piu' lasciare una bozza `NeedsReview` vuota (schermata di revisione normale); l'esito deve essere distinto e osservabile da API/UI. In piu' l'anteprima read-only del reprocess.

| Criterio | Esito | Prova |
|---|---|---|
| Ogni causa di fallimento -> error code del job + bozza `Failed`, nessuna riga applicata | PASS | `A_failed_extraction_names_its_cause...` (10 casi theory) |
| Fallimento parziale -> `NeedsReview`, `IncompleteCoverage` visibile | PASS | `A_partial_failure_stays_an_incomplete_review...` |
| Valori utente non persi con estrazione fallita; revisioni pubblicate intatte | PASS | `A_failed_extraction_never_overwrites_values...`, `Reprocess_preserves_published_content...` (aggiornato) |
| Bozza a zero righe non confermabile con la sola attestazione di copertura | PASS | `A_zero_line_draft_cannot_be_confirmed...` |
| Anteprima reprocess: contenuto + authz | PASS | `Reprocess_preview_shows...`, `Reprocess_preview_is_scoped...` |
| Precedenza tra cause diverse | PASS | `When_segments_fail_differently_the_most_actionable_cause_wins` |

Non tentato: replay del singolo specialista (solo valutazione di fattibilita', sotto).

## Modifiche

Infrastruttura (nessuna migrazione, nessun cambio di schema; `ProcessingError` e' testo):
- `Extraction/ReceiptExtractorStage.cs`: nuova `ExtractionFailureCause` (mappa gli errori di osservazione dei segmenti sulla causa del job, solo quando nessun segmento e' stato letto). Mappatura: `NoCompliantEndpoint`->NoCompliantEndpoint; `ReasoningBudgetExhausted`->ReasoningBudgetExhausted; `Truncated`->ExtractionTruncated; `InvalidSchema|MalformedOutput|InvalidOutputReference|InvalidSegmentReference|UnsupportedPrintedControlCharacter`->InvalidOutput; `Unavailable|UnsupportedCapability|RateLimited|ContextLimit|Timeout|ProviderFailure|InvalidInput`->ProviderFailure; altro (BudgetExceeded del cap chiamate, NotProcessed, CheckpointMismatch, DerivedImageUnavailable)->nessuna causa specifica (resta `StageFailed`). **Precedenza quando piu' segmenti falliscono in modo diverso** (piu' specifica/azionabile prima): NoCompliantEndpoint > ReasoningBudgetExhausted > ExtractionTruncated > InvalidOutput > ProviderFailure > StageFailed. Motivo: prima cio' che richiede un intervento dell'amministratore (policy/modello), poi budget/reasoning, poi risposta fuori contratto, poi guasto generico del provider.
- `Extraction/ReceiptExtractionMapper.cs`: `RecordFailure` scrive la riga di review (`receipt_draft_extractions.review_json`) per un'estrazione che non ha letto nulla, con i segmenti falliti e i warning `<codice errore>`, `ExtractionFailed`, `IncompleteCoverage`; non tocca la bozza (nessuna intestazione, riga, frammento, fingerprint).
- `Processing/ProcessingJobStore.cs`: `HasRead`/`ApplyOrRecord`. Se nessun segmento ha un valore la bozza termina `Failed` (prima: `NeedsReview` perche' `review = Extraction is not null`), in tutti i rami (fallimento, deadline, transitorio esaurito). Transitorio esaurito senza alcun segmento letto (e senza budget chiamate esaurito) ora registra `ProviderFailure` invece di `Transient`; con segmenti letti resta `Transient`.

API (`src/backend/bBasket.Api/Receipts`):
- Nuovo `ReceiptExtractionStatus.cs`: calcola `Outcome` (Completed | Incomplete | Failed | null) dal job di estrazione piu' recente + riga di review, e il dettaglio del fallimento (specialista/provider/modello/contratto/finish/token dall'ultima riga fallita del ledger `processing.ai_usage_calls`, sola lettura, mai prompt/immagini/output; `segmentErrors` dai segmenti falliti). Un segmento con valore ma `IncompleteCoverage` conta come letto.
- `ReceiptContracts.cs`, `ReceiptWorkflow.cs`: campi aggiunti in coda e opzionali (compatibili): `ReceiptJobView` (+`extractionOutcome`, +`failure`), `ReceiptDraftView` (+`extractionJobId`, +`extractionOutcome`, +`extractionErrorCode`, +`extractionFailure`). `ReceiptPublicationContracts.cs`/`ReceiptHistory.cs`: `ReceiptListItem` +`workingDraftStatus`.
- `ReceiptPublicationWorkflow.cs`: gate `NoLinesExtracted` (severity `Required`) nella review per qualunque bozza senza righe; `canConfirmNormally` e `canConfirmWithException` false; l'attestazione di copertura non lo supera; sparisce appena esiste una riga (anche inserita a mano: l'edit porta `Failed`->`NeedsReview`). Il ledger di dominio non e' stato toccato.
- Nuovo `ReceiptReprocessPreview.cs` + endpoint `GET /api/v1/receipts/{receiptId}/reprocess-preview` (operation `PreviewReceiptReprocess`), stesso gruppo/autorizzazione del reprocess (`BasketPolicies.Workspace`, ricevuta del workspace, 404 se altro workspace/inesistente, 409 `receipt_voided`). Usa solo metodi pubblici di `AiConfigurationStore` (`PinCurrentAsync`, `GetAsync`, `ResolvePinAsync`, `ProviderSettingsCurrent`); non crea bozze/job.
- `ReceiptEndpoints.cs`: registrazione DI di `ReceiptReprocessPreview`.

Effetto collaterale voluto: `GET .../drafts/{id}/extraction` ora risponde 200 (non 404) anche per un'estrazione fallita (riga diagnostica); la UI deve guardare `extractionOutcome` prima di mostrare la review.

### Forme JSON per il frontend (camelCase)

`GET /api/v1/jobs/{id}`:
```json
{ "id": "...", "receiptId": "...", "draftId": "...", "status": "Failed", "attempt": 1, "nextAttemptAt": null,
  "errorCode": "ReasoningBudgetExhausted",
  "extractionOutcome": "Failed",
  "failure": { "specialist": "ReceiptExtractor", "provider": "Sparky", "model": "...", "contractVersion": "...",
               "failureCode": "ReasoningBudgetExhausted", "finishReason": "length", "outputTokens": 4096, "reasoningTokens": 4096,
               "segmentErrors": ["ReasoningBudgetExhausted"] } }
```
`extractionOutcome`: `Completed` | `Incomplete` | `Failed` | `null` (job in corso/annullato o di tipo Resolution). `failure` presente solo con `Failed`; i campi specialist/provider/model/... possono essere `null` (nessuna chiamata dispatchata o riga ledger assente); `segmentErrors` e' sempre un array.

`GET /api/v1/receipts/{receiptId}/drafts/{draftId}` (campi nuovi, in coda; quelli esistenti invariati):
```json
{ "...": "...", "status": "Failed", "extractionJobId": "...", "extractionOutcome": "Failed",
  "extractionErrorCode": "ExtractionTruncated", "extractionFailure": { "...come sopra..." } }
```
Per una bozza mai estratta (manuale) i quattro campi sono `null`. `extractionErrorCode` e' il `lastError` del job solo se il job e' `Failed` (con `Incomplete` puo' valere p.es. `DeadlineExpired`).

`GET /api/v1/receipts/{receiptId}/drafts/{draftId}/review`: nuovo issue `{ "code": "NoLinesExtracted", "severity": "Required", "entityId": null, "expectedAmount": null, "actualAmount": null }` per bozze senza righe; `confirm` risponde 422 `confirmation_requires_review` con la review nel body.

`GET /api/v1/receipts` (items): +`workingDraftStatus` (`Draft|Processing|NeedsReview|Failed|...|null`).

`GET /api/v1/receipts/{receiptId}/reprocess-preview`:
```json
{ "receiptId": "...", "available": true, "unavailableReason": null, "configurationVersion": 3,
  "specialists": [
    { "specialist": "ReceiptTranscriber", "phase": "Extraction", "provider": "Sparky", "model": "...", "contractVersion": "...",
      "reasoning": { "mode": "Off", "effort": null, "maxTokens": null }, "maxOutputTokens": 8192 },
    { "specialist": "ReceiptExtractor", "phase": "Extraction", "...": "..." },
    { "specialist": "ProductResolver", "phase": "Resolution", "...": "..." },
    { "specialist": "MerchandiseClassifier", "phase": "Resolution", "...": "..." } ],
  "lastFailedJob": { "jobId": "...", "draftId": "...", "errorCode": "ExtractionTruncated", "failedAt": "...", "failure": { "...": "..." } },
  "sameAsLastFailed": true }
```
`reasoning` e `maxOutputTokens` `null` = pin legacy (nessuna impostazione registrata). `reasoning.mode`: `Off|Effort|Budget|ModelDefault`. Gli specialisti non configurati sono omessi; `available=false` con `unavailableReason` `ai_configuration_unavailable` (specialisti di estrazione senza provider disponibile) o `processing_unavailable`. `lastFailedJob` e' `null` se non ci sono job di estrazione falliti; `sameAsLastFailed` e' true solo se i pin dei 4 specialisti sono uguali (record equality, inclusi reasoning/budget/contratto) a quelli del job fallito e le impostazioni provider (URL/chiave/switch) non sono cambiate da allora.

### Codici di errore del job e testi italiani suggeriti

| `errorCode` | Testo suggerito |
|---|---|
| `ReasoningBudgetExhausted` | "Il modello ha esaurito il budget di generazione ragionando, senza produrre una risposta. Riprova con un budget maggiore o senza ragionamento." |
| `ExtractionTruncated` | "La risposta del modello e' stata troncata al limite di generazione. Aumenta il budget o scegli un altro modello." |
| `InvalidOutput` | "Il modello ha risposto in un formato non valido. Riprova o inserisci le righe a mano." |
| `ProviderFailure` | "Il provider AI non ha risposto correttamente (errore, indisponibile o funzione non supportata). Riprova piu' tardi." |
| `NoCompliantEndpoint` | "Nessun endpoint del provider rispetta la policy dati per il modello scelto. Cambia modello o policy dal pannello AI." |
| `StageFailed` | "Estrazione non riuscita." |
| `Transient` | "Errore temporaneo: i tentativi sono terminati." |
| `BudgetExceeded` | "Limite di chiamate AI del lavoro raggiunto." |
| `DeadlineExpired` | "Tempo massimo di elaborazione scaduto." |
| `RecoveryMissing` | "Elaborazione interrotta: riprova." |
| `TargetChanged` / `AuthorizationRevoked` | "Elaborazione annullata: la bozza e' cambiata o l'accesso e' stato revocato." |

Esiti per la UI: `Failed` -> "Estrazione fallita" + azioni Riprova (anteprima reprocess) / Inserisci a mano; `Incomplete` -> revisione con avviso "Lettura incompleta: controlla che non manchino righe" (non nasconderlo; il warning `IncompleteCoverage` e le anomalie restano nel `/extraction`); `Completed` -> revisione normale. Issue `NoLinesExtracted`: "Nessuna riga estratta: aggiungi almeno una riga o riprova l'estrazione."

## Test ed evidenze

| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| `dotnet build src/backend/bBasket.sln -c Release` | .NET 10, locale | 0 | PASS | 0 errori, 0 avvisi |
| `dotnet test tests/bBasket.Api.Tests/bBasket.Api.Tests.csproj -c Release --filter "FullyQualifiedName~ReceiptExtractionTests\|FullyQualifiedName~ReceiptPublicationTests"` (BBASKET_TEST_POSTGRES) | PostgreSQL 55432 usa-e-getta | 0 | PASS | 35/35 (nuovi: 10 theory + 6 fact in `ReceiptExtractionFailureTests.cs`) |
| `dotnet test tests/bBasket.Api.Tests/bBasket.Api.Tests.csproj -c Release` | idem | 0 | PASS | 1189 superati, 0 falliti, 0 ignorati |

Test esistenti aggiornati per il nuovo comportamento voluto: `Unusable_responses_go_to_manual_review_without_fabricating_lines` (bozza `Failed`, zero righe) e `Reprocess_preserves_published_content_and_void_fences_even_a_running_job` (bozza reprocess `Failed`, esito `Failed`, `InvalidOutput`). Aggiunto `PostgresTheoryAttribute` in `IdentityHttpTests.cs`; `ReceiptExtractionTests` e' ora `partial`. Nessuna chiamata AI reale; live non eseguito.

## Blocchi/rischi

- OpenAPI snapshot / client generato: da rigenerare dal coordinatore (nuovi campi su job/draft/list, nuovo endpoint `PreviewReceiptReprocess`, nuovo issue code). Nessun test del progetto API ha fallito per lo snapshot.
- Il worktree dell'agente partiva da 948cf78 invece di 2890fa3: riallineato con `reset --hard` su albero pulito.
- Una bozza `Failed` ha ora una riga `receipt_draft_extractions` (diagnostica, `coverage_complete=false`, nessun contenuto applicato): la UI che usa `/extraction` come segnale "ha estrazione" deve usare `extractionOutcome`.
- Il gate `NoLinesExtracted` vale per qualunque bozza senza righe (non solo estratte da AI): una bozza senza righe non e' mai pubblicabile comunque (`MissingEconomicComponent`/`ComputedDue` nullo), quindi nessuna regressione attesa.
- Transitorio esaurito senza segmenti letti: il codice passa da `Transient` a `ProviderFailure` (cambio visibile ai client che leggevano `Transient`). `DeadlineExpired` e `BudgetExceeded` invariati.
- `sameAsLastFailed` confronta pin e versione impostazioni provider, non il modello "effettivo" sul server (es. quantizzazione/URL cambiato senza bump di versione): euristica di avviso, non garanzia.
- Il dettaglio specialista/modello dipende dal ledger: con provider Fake o chiamata non dispatchata i campi sono `null`.
- `ReceiptExtractionStatus.ForDraftAsync` aggiunge 1-3 query a ogni lettura bozza (job, riga review, ledger solo se `Failed`).
- Nessuna modifica a `Infrastructure/Ai`, `Api/Ai`, migrazioni, frontend, prompt/contratti, board/LATEST. Nessuna richiesta fuori ownership.

## Valutazione fattibilita': replay del solo ReceiptExtractor da diagnostica catturata (nessuna implementazione)

Cosa e' catturato (`StorageExtractionDiagnostics`, tabella `receipt_extraction_diagnostics` + oggetti nel private storage del workspace, ritenzione 72 h di default, max 336 h, tetto per artefatto e per job): per segmento/tile `tile-image` (solo SHA-256 e dimensione, non i byte), `pin` (contratto, versione, provider, modello), `transcriber-raw`, `layout-parsed|refined|merged`, `evidence`, `interpreter-prompt` (testo completo dell'input dell'interprete = specialista `ReceiptExtractor`), `interpreter-raw`, `spatial-outcomes`, `assembled`, `ledger`, `anomalies`.

Per rigiocare solo il `ReceiptExtractor` (interprete) con lo stesso input basta `interpreter-prompt` (`AiInput(prompt, [])`, nessuna immagine); `evidence` + geometria del segmento servono poi per ri-assemblare (`ReceiptReferenceAssembler.Assemble`) e confrontare con `assembled`.

Cosa manca:
1. La cattura e' disabilitata di default e a ritenzione breve: senza opt-in prima del fallimento non c'e' nulla da rigiocare.
2. Se il fallimento e' nel `ReceiptTranscriber` (prima dell'interprete) non esiste alcun `interpreter-prompt`: il replay del solo extractor non e' possibile; servirebbe rigiocare il trascrittore, che richiede l'immagine del tile (ricostruibile dal derivato in storage e dalla geometria/hash, verificando l'hash catturato).
3. Un punto di ingresso: oggi l'harness gira solo dentro un job (`RunForJobAsync`, ledger/budget del job, pin del job). Serve un'operazione "replay" (nuovo `AiOperationKind` oppure `Direct`) con pin esplicito/corrente, ledger dedicato e vincolo di budget/idempotenza, autorizzata come il reprocess.
4. Un percorso di applicazione: il risultato rigiocato deve passare da assemblaggio + `ReceiptExtractionMapper` su una bozza che ha tutti i segmenti, oppure restare solo diagnostico (confronto) senza toccare la bozza. La seconda opzione e' molto meno rischiosa e non richiede fence di versione.
5. UI/permessi: a chi e' consentito (dati privati della ricevuta, costo), e come mostrare il confronto.

Stima: replay solo diagnostico (admin/dev, un segmento, nessuna scrittura sulla bozza) circa 1-2 giorni (endpoint + lettura artefatto + chiamata harness + ledger + test); replay con applicazione alla bozza e ripresa del job circa 3-5 giorni (fence di versione, checkpoint per segmento, interazione con budget e reprocess). Alternativa piu' economica e gia' in questo handoff: l'anteprima del reprocess con `sameAsLastFailed` evita di ripetere alla cieca la stessa configurazione.

## Ripresa

Prossimo passo atomico: il coordinatore integra il commit di B2, rigenera OpenAPI e client generato (`ReceiptJobView`, `ReceiptDraftView`, `ReceiptListItem`, `ReprocessPreviewView`, endpoint `PreviewReceiptReprocess`) e affida il frontend (stato "estrazione fallita", avviso "Incompleta", dialogo di conferma reprocess con anteprima e avviso `sameAsLastFailed`). Dipendenze: B1 per la semantica di `Reasoning`/`MaxOutputTokens` nei pin e per `AiFailureCode.ReasoningBudgetExhausted` prodotto dai provider (qui solo consumato; nel test e' simulato dal fixture). Non rifare: mappatura cause, gate `NoLinesExtracted`, anteprima. Checklist: diff reviewed, tests recorded, secrets excluded (nessun dato reale, solo fixture sintetiche), handoff persisted, coordinator notified. Il coordinatore aggiorna board/LATEST; il subagente non li modifica.

## Fix review (2026-12-07, base 3c34aa9)

1. `sameAsLastFailed` (`ReceiptReprocessPreview.cs`): ora considera solo l'ultimo job di estrazione della ricevuta (esclusi i Cancelled); e' true solo se quel job e' `Failed` con causa legata alla configurazione (ReasoningBudgetExhausted, ExtractionTruncated, InvalidOutput, NoCompliantEndpoint, ProviderFailure) e pin/impostazioni provider coincidono. `lastFailedJob` resta informativo (ultimo job fallito). Test: causa non di configurazione (DeadlineExpired) -> false; job successivo `Succeeded` -> false con `lastFailedJob` ancora presente.
2. Root fix della riga diagnostica: `RecordFailure` rimosso. Un'estrazione che non legge nulla NON scrive piu' alcuna riga in `receipt_draft_extractions` (nessuna colonna marcatore disponibile, nessuna migrazione), quindi i sei lettori "ultima estrazione applicata" (evidence, nomi AI, store code, recompute x2, `extraction_required`) e `ExtractionApplied` restano coerenti per costruzione e un'estrazione buona precedente non viene oscurata. La diagnostica del fallimento e' nelle osservazioni di `receipt_extraction_segments` (segmenti con errore) piu' ledger e `job.last_error`; `extractionOutcome`/`extractionFailure` (job e bozza) le leggono da li'. Comportamento risultante: bozza `Failed` senza estrazione propria -> `GET .../extraction` 404 (come prima del fix B2), recompute 409 `extraction_required`; con una buona estrazione precedente `/extraction` e recompute continuano a usarla (e la bozza mostra `extractionOutcome=Failed` dal job piu' recente). Aggiornati i test che leggevano i warning dal `/extraction` di una bozza fallita.
Test: nuovi `A_failed_new_extraction_leaves_the_previous_good_one_effective...`, `Recompute_on_a_failed_draft_with_nothing_read_is_refused_as_extraction_required`; suite completa 1217/1217, exit 0.
