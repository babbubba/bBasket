# Handoff 20261202 / OR10 (issue #2 punti 1-2) / coordinatore

- Timestamp UTC: 2026-12-02
- Parent session ID / task packet path: sessione cloud Claude Code (coordinatore unico per OR10); nessun packet separato, scope = issue [#2](https://github.com/babbubba/bBasket/issues/2) punti 1 e 2
- Handoff file destination and transfer to coordinator (source + canonical path): `docs/handoffs/20261202-OR10-issue2-error-reason.md`
- Active lock paths / claimed UTC: nessuno (rilasciati al merge)
- Autore/role (coordinator/subagent): coordinatore, esecuzione diretta (eccezione motivata: task circoscritto, nessun subagente)
- Requested / actual model ID and effort: Unknown / Unknown (vedi metadati sessione)
- Escalation / delegation count: nessuna / 0
- Usage metrics: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD: `lfr/lucid-carson-qq8z0f` da `dev` `36009fa`, merge su `dev` autorizzato dal committente
- Assigned task, R IDs, gate, owner: OR10 = issue #2 punti 1-2; gate OR-G2/OR-G4 restano BLOCKED (nessuna chiamata live)
- Stato proposto: DONE candidate (live NOT RUN)
- Handoff precedenti consultati: OR09, X4 packet (solo per evitare sovrapposizioni)
- Spec/ADR: ADR-33 (policy fissa), ADR-34; nessun cambio di policy

## Scope e risultato
Fatto in parallelo a X4 (branch `feature/x4-stores-prices`, altro operatore): nessun file in comune salvo lo snapshot OpenAPI e il client generato (chi mergia per secondo rigenera). Nessuna migrazione.

| Criterio | Esito | Prova |
|---|---|---|
| P1 motivo dell'errore nel log: status HTTP, `error.code`, provider, `error.message` sanificato (una riga, controlli rimossi, `sk-…` redatto, max 200), mai `metadata.raw`/prompt/immagini/chiave | PASS | `OpenRouterDataPolicyTests.The_refusal_reason_is_logged_sanitized...`, `Sanitize_...` |
| P1 invariante OR02 preservato: il messaggio upstream NON entra in `AiFailure.Detail` (solo `openrouter http=.. code=.. provider=..`) | PASS | `OpenRouterTests.Http_errors_map...` invariato e verde |
| P1 codice specifico `NoCompliantEndpoint` (404 «No endpoints found…»/«No allowed providers…», anche su 200 con `error`), non transitorio; modello inesistente resta `Unavailable` | PASS | 4 test `OpenRouterDataPolicyTests` |
| P1 propagazione: ledger `error_code`, job scontrino `LastError=NoCompliantEndpoint` senza retry, warning di segmento, job nutrizione `NoCompliantEndpoint`; UI: dashboard consumi, pagina scontrino (messaggio e anomalia) | PASS (backend), UI typecheck/lint/build | `ReceiptExtractionTests.A_data_policy_refusal_fails_the_job...` |
| P2 avviso nel pannello Specialisti per modelli senza endpoint ZDR compatibili (`:free` → solo endpoint a prezzo zero; endpoint deve supportare `response_format`, `structured_outputs` e `temperature` se il modello li usa) | PASS (logica), UI non verificata in browser | `OpenRouterDataPolicyTests` (4 test ZDR) |
| P2 solo metadati pubblici, cache con il catalogo (TTL 15 min, errore = sconosciuto per 60 s, reset al cambio URL/chiave), nessun blocco del salvataggio, nessuna chiamata d'inferenza | PASS | `The_zdr_list_is_cached_separately...` |

## Modifiche
- `Ai/AiTypes.cs`: `AiFailureCode.NoCompliantEndpoint`.
- `Ai/OpenRouterProvider.cs`: lettura `error{code,message,metadata.provider_name}`, `MapError`, `Describe`, `Sanitize`, log Warning con `ILogger<OpenRouterProvider>` (iniettato via `AiProviderRouter`).
- `Ai/OpenRouterCatalog.cs`: `canonical_slug`, `GetZdrEndpointsAsync` (`GET {BaseUrl}/endpoints/zdr`, cache separata, non tocca le richieste `/models`), `ParseZdr`, `OpenRouterDataPolicy.Evaluate`, `AiDataPolicy(Status, Reason)`.
- `Ai/AiConfigurationStore.cs`, `Api/Ai/AiConfigurationEndpoints.cs`: `ModelDto.dataPolicy {status: Unknown|Compliant|NoCompliantEndpoint, reason}` (null per provider locali); attesa ZDR max 5 s, errore = Unknown.
- `Processing/ProcessingJob.cs`, `ProcessingJobStore.cs`, `Extraction/ReceiptExtractorStage.cs`: `ProcessingError.NoCompliantEndpoint`, `ProcessingResult.Error`.
- `NutritionExtraction/*`: `NutritionJobError.NoCompliantEndpoint`.
- Frontend: `admin/ai-admin.*` (badge «Nessun endpoint ZDR» e nota), `admin/ai-usage.ts`, `receipts/receipt-detail.*`; OpenAPI (solo `DataPolicyDto`/`ModelDto`) e client rigenerati.
- Test: `OpenRouterDataPolicyTests.cs` (nuovo), `ReceiptExtractionTests.cs` (+1), `AiProviderSettingsTests.cs` (cast per ambiguità del costruttore, semantica invariata).
- Enum persistiti come stringhe (max 32, nessun CHECK): nessuna migrazione.

## Test ed evidenze
| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| `dotnet test tests/bBasket.Api.Tests` (suite completa) | SDK 10.0.115 (Ubuntu; global.json chiede 10.0.404, eseguito con global.json fuori repo), PostgreSQL 16.15 locale effimero | 0 | PASS | 642/642 (629 + 13 nuovi) |
| `npm run api:generate` / `api:check` / `typecheck` / `lint` / `build` | node 22.23 | 0/0/0/0/0 | PASS | — |
| Smoke browser del pannello | — | — | NOT RUN | serve catalogo OpenRouter raggiungibile o stub; avviso coperto da test della logica |
| Live OpenRouter | — | — | NOT RUN | nessuna chiave/autorizzazione di spesa (OR-G2/G4 BLOCKED); rete sessione blocca openrouter.ai |

CI (PostgreSQL 18.7, SDK pinnato) verifica il merge su `dev`.

## Blocchi/rischi
- Schema `/endpoints/zdr` (`data[].model_id` permaslug, `pricing`, `supported_parameters`) preso dalla specifica OpenAPI pubblicata (mirror), non verificato live; il formato inatteso produce `Unknown`, mai falsi avvisi. Il riconoscimento `:free` usa il prezzo zero degli endpoint.
- Il riconoscimento di `NoCompliantEndpoint` si basa sul testo del messaggio OpenRouter («No endpoints found…»/«No allowed providers…»): se cambia, l'errore torna `Unavailable` (log comunque informativo).
- Punto 3 (flag `data_collection`, richiede ADR-35 e migrazione): pianificato per il 2026-12-03 04:30 Europe/Rome, solo se X4 è già su `dev`.

## Ripresa
Prossimo: punto 3 (vedi sopra). Da non rifare: P1/P2. Checklist: diff reviewed, tests recorded, secrets excluded, handoff persisted.
