# Handoff 20261207 / B1 / subagent (reasoning per specialista, budget, telemetria)

- Timestamp UTC: 2026-12-07
- Parent session ID / task packet path: coordinatore, prompt operativo B1 (fix `feature/or-reasoning-robustness`)
- Handoff file destination and transfer to coordinator (source + canonical path): `docs/handoffs/20261207-B1-reasoning-budget.md` nel worktree; il coordinatore lo integra
- Active lock paths / claimed UTC: ownership `Infrastructure/Ai/*`, `Api/Ai/*`, migrazione EF unica, test relativi
- Autore/role: subagent B1
- Requested / actual model ID and effort: Sonnet 5.5, effort basso (richiesto dal coordinatore) / Unknown
- Escalation / delegation count: nessuna / 0
- Usage metrics: NOT AVAILABLE
- Branch/worktree: `worktree-agent-a6167def2607740e3`; start HEAD 2890fa3 (il worktree partiva da 948cf78, riportato a 2890fa3 con reset prima di scrivere); end HEAD vedi commit sotto
- Assigned task, R IDs, gate, owner: P1, P7, P2, P4, P6 (nessun R ID di spec)
- Stato proposto: DONE candidate (revisione richiesta)
- Handoff precedenti consultati: nessuno
- Spec/ADR consultate: AGENTS.md, ADR-33/34/35 (letti nei commenti del codice), documentazione OpenRouter (reasoning, privacy, ZDR)

## Scope e risultato

Reasoning per specialista salvato nella revisione di configurazione (tramite il pin), budget di generazione per specialista, capacita' del catalogo, verifica di contratto distinta dalla raggiungibilita', telemetria nel ledger, preflight ZDR in modalita' protetta.

| Criterio | Esito | Prova |
|---|---|---|
| Nuova selezione = `Off` esplicito + budget contratto | PASS | `A_new_selection_defaults_to_explicit_off_and_the_contract_budget` |
| Revisione legacy (campi null) = nessun parametro `reasoning`, budget contratto | PASS | `Reasoning_and_budget_are_pinned_per_specialist_and_a_legacy_revision_keeps_sending_no_reasoning`, `Model_default_and_legacy_pins_send_no_reasoning_key` |
| Validazione contro capacita' con codici sanitizzati | PASS | `Incompatible_reasoning_combinations_*`, `Budget_values_outside_*`, `Sparky_and_fake_accept_only_off_*` |
| Corpo HTTP per ogni modalita' (byte inviati) | PASS | `AiReasoningBodyTests` (Off, Effort, Budget, ModelDefault, legacy, modello senza reasoning, catalogo ignoto) |
| `max_tokens` = pin ?? default contratto, nessun aumento/retry automatico | PASS | `The_generation_budget_sent_is_the_pinned_one_*` |
| `ReasoningBudgetExhausted` | PASS | `Length_with_no_visible_answer_and_reasoning_tokens_*`, `A_reasoning_budget_failure_is_metered_*` |
| Colonne ledger + migrazione (DB nuovo e sopra la catena) | PASS | `AiReasoningLedgerTests`, `The_telemetry_migration_applies_on_top_of_the_released_chain_*` |
| Verifica di contratto (una chiamata fatturata, input sintetico, stessa validazione) | PASS (fake HTTP) | `Verification_*` |
| Preflight ZDR fail-fast | PASS | `Protected_preflight_*`, `A_failed_preflight_sends_nothing_*` |
| Sparky invariato | PASS | adapter Sparky non modificato (solo mapping del codice di fallimento se il server riporta reasoning tokens); test Sparky esistenti verdi |

Non tentato: verifica di contratto per specialisti diversi da ReceiptExtractor (ProductResolver/MerchandiseClassifier richiedono ID ammessi, Transcriber/Nutrition richiedono immagini: risposta `422 verification_specialist_unsupported`). Nessuna chiamata reale a OpenRouter.

## Modifiche

Commit: vedi `git log` del branch (primo commit `b3078f0`, poi i test e il fix del test di migrazione).

- `AiReasoningPolicy.cs` (nuovo): regole di validazione, limiti (budget generazione 256..32768; budget reasoning >= 256 e <= generazione - 256), codici testuali (`off`, `effort:low`, `budget:1024`, `model-default`, `legacy-unset`, `sparky-deploy`).
- `OpenRouterCatalog.cs`: parsing di `reasoning{mandatory, default_enabled, supports_max_tokens, supported_efforts}` (efforts solo `^[a-z]{3,16}$`), `SupportsReasoning` (tri-stato per l'adapter), `HasCompliantEndpointAsync`, avvisi di compatibilita' (`reasoning_default_on`, `reasoning_mandatory_off_incompatible`, `max_completion_below_contract_budget`, `structured_outputs_unsupported`; solo warning, mai Incompatible).
- `OpenRouterProvider.cs`: `reasoning` nel body (Off -> `{"enabled":false}` solo se il modello supporta il parametro o e' ignoto; Effort -> `{"effort":e}`; Budget -> `{"max_tokens":n}`; ModelDefault/legacy -> niente; `exclude` mai usato), preflight, mapping `finish=length` + contenuto vuoto + reasoning tokens > 0 -> `ReasoningBudgetExhausted`.
- `AiConfigurationStore.cs`: `SaveAsync` con reasoning e budget (overload, firma vecchia mantenuta), `AiSelection` con `Reasoning`, `MaxOutputTokens`, `ReasoningCode`, `EffectiveMaxOutputTokens`; `AiModelEntry.Reasoning`. Per Sparky/Fake si accetta solo Off e non si pinna alcun reasoning (resta il flag di deploy); il budget viene pinnato.
- `AiRegistration.cs`: router Sparky confronta il pin ignorando `Reasoning`/`MaxOutputTokens`; collega preflight e `SupportsReasoning`; registra `AiContractVerification`.
- `AiHarness.cs`: invia `pin.MaxOutputTokens ?? contract.MaxOutputTokens`; `Map` ora `internal` (riuso nella verifica).
- `AiContractVerification.cs` (nuovo): verifica di contratto per ReceiptExtractor; scontrino sintetico (negozio inventato, 3 righe, totale, contanti, resto) -> `ReceiptReferenceAssembler.Prepare` -> `HarnessReceiptExtractor.InterpreterPrompt` (stesso formato della stage); operazione ledger `Verification` (nuovo valore enum in coda); condivide il limitatore del probe.
- `AiUsageLedger.cs`: colonne `max_output_tokens_requested`, `reasoning_requested`, `visible_output_tokens`, `visible_output_measured` (derivato = output - reasoning, `measured=false`; null se manca il reasoning riportato) + 2 CHECK.
- `AiProviders.cs`: Sparky mappa `ReasoningBudgetExhausted` se il server riporta `ReasoningTokenCount` (llama.cpp oggi non lo fa).
- `AiContracts.cs`: solo helper `DefaultMaxOutputTokens` (nessun prompt/schema/versione toccati).
- Migrazione `20261207015450_AiReasoningTelemetry` (solo `ADD COLUMN` nullable + 2 CHECK; Down reversibile).
- Test: `AiReasoningBudgetTests.cs` (nuovo), 2 test in `AiConfigurationHttpTests.cs`, adeguato `AmountAttestationAuditTests` (si aspettava AttestationAudit come ultima migrazione: ora i pending sono due).
- Commit: nessun trailer co-author (AGENTS.md e prompt); il reminder di sistema chiedeva un trailer, ha prevalso la regola di progetto.

### API/DTO per il frontend (JSON esatto, camelCase)

`PUT /api/v1/admin/ai/specialists/{specialist}` (If-Match come prima), body:
```json
{ "provider": "OpenRouter", "model": "qwen/qwen3.8-flash",
  "reasoning": { "mode": "Off" | "Effort" | "Budget" | "ModelDefault", "effort": "low", "maxTokens": 1024 },
  "maxOutputTokens": 4096 }
```
`reasoning` assente = `Off`; `maxOutputTokens` assente = default del contratto (ReceiptExtractor 4096). `effort` solo per Effort, `maxTokens` solo per Budget. Errori (`code` nel problem): 400 `reasoning_invalid`, `reasoning_budget_out_of_range`, `reasoning_budget_leaves_no_output_room`, `max_output_tokens_out_of_range`; 422 `reasoning_not_supported` (Sparky/Fake non-Off), `reasoning_off_unsupported`, `reasoning_effort_unsupported`, `reasoning_budget_unsupported`, `max_output_tokens_above_model_limit`. Propieta' sconosciute nel body danno 500 `request_failed` (comportamento preesistente del gestore globale, anche per i campi top-level; non toccato).

Risposta di `GET/PUT /specialists`, ogni elemento di `selections`:
```json
{ "specialist": "ReceiptExtractor", "model": "...", "provider": "OpenRouter", "contractVersion": "receipt-interpret-v5",
  "reasoning": { "mode": "Off", "effort": null, "maxTokens": null },
  "maxOutputTokens": 4096, "reasoningCode": "off", "effectiveMaxOutputTokens": 4096 }
```
`reasoning` e `maxOutputTokens` null = revisione legacy o provider locale; `reasoningCode`: `off | effort:{e} | budget:{n} | model-default | legacy-unset | sparky-deploy` (null per Fake).

`GET /admin/ai/models`: ogni modello ha `reasoning: { supported, mandatory, defaultEnabled, supportsMaxTokens, supportedEfforts: [] } | null` (null per provider locali) e ogni `compatibility[]` ha `warnings: string[]` (codici sopra).

`POST /admin/ai/models/probe` invariato, risposta con in piu' `kind: "reachability"`.

`POST /admin/ai/models/verify-contract` (nuovo, azione esplicita, una chiamata fatturata, 429 `probe_in_progress`/`probe_rate_limited` condivisi col probe, 409 `budget_exceeded`):
```json
{ "specialist": "ReceiptExtractor", "provider": "OpenRouter", "model": "...", "reasoning": {"mode":"Off"}, "maxOutputTokens": 4096 }
```
risposta:
```json
{ "kind": "contract-verification", "passed": true, "failureCode": null,
  "checks": [{"name":"provider_accepted_request","passed":true},{"name":"finish_stop","passed":true},{"name":"schema_valid","passed":true},{"name":"items_found","passed":true}],
  "warnings": ["headroom_low"], "specialist": "ReceiptExtractor", "contractVersion": "receipt-interpret-v5", "reasoning": "off",
  "maxOutputTokens": 4096, "finishReason": "stop", "schemaValid": true, "actualModel": "...", "upstreamProvider": "...",
  "inputTokens": 300, "outputTokens": 900, "reasoningTokens": 0, "visibleOutputTokens": 900, "visibleOutputMeasured": false,
  "headroomTokens": 3196, "headroomPercent": 78, "costUsd": 0.0004, "latencyMs": 2100, "generationId": "gen-..." }
```
`passed` dipende solo dai primi 3 check (`items_found` e' informativo). Warning: `reasoning_tokens_despite_off`, `reasoning_over_half_of_output`, `headroom_low` (< 25%), `budget_exhausted`. Errori: 422 `verification_provider_unsupported`, `verification_specialist_unsupported` e quelli di salvataggio.

`GET /admin/ai/usage/calls`: ogni call ha in piu' `maxOutputTokensRequested`, `reasoningRequested`, `visibleOutputTokens`, `visibleOutputMeasured` (null per righe vecchie).

Il rigenerare OpenAPI snapshot e client TS e' lasciato al coordinatore.

## Test ed evidenze

| Comando | Ambiente | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| `dotnet build src/backend/bBasket.sln -c Release` | .NET 10, locale | 0 | PASS | 0 avvisi, 0 errori |
| `dotnet test ... --filter FullyQualifiedName~Ai\|OpenRouter` (pre-test nuovi) | Postgres disposable | 0 | PASS | 331/331 |
| `dotnet test ... --filter FullyQualifiedName~AiReasoning` | idem | 0 | PASS | 24/24 |
| `dotnet test ... --filter FullyQualifiedName~AiConfigurationHttp` | idem | 0 | PASS | 6/6 |
| suite completa (prima run: 1 fallimento nel test di migrazione AttestationAudit che assumeva di essere l ultima migrazione, corretto) | idem | 0 | PASS | 1199/1199 |

Omessi: nessuna chiamata live a OpenRouter o Sparky (vietato; il comportamento reale del campo `reasoning` di `qwen/qwen3.8-flash` resta da provare con una verifica di contratto manuale dall'admin dopo il merge). Frontend e OpenAPI fuori ownership.

## Blocchi/rischi

- `Off` con catalogo ignoto (cache vuota dopo un reset) viene inviato comunque; con `require_parameters: true` un endpoint che non accetta `reasoning` darebbe `NoCompliantEndpoint` esplicito invece di consumare il budget in silenzio.
- Il preflight ZDR scatta solo se catalogo e lista ZDR pubblica sono noti e non c'e' nessun endpoint per il modello (motivi `no_zdr_endpoint*`); incompatibilita' di parametri la decide OpenRouter. Per `qwen/qwen3.8-flash` (solo Alibaba, nessun ZDR) in modalita' protetta la chiamata ora fallisce subito con `NoCompliantEndpoint`, senza invio.
- Il fallimento di preflight viene registrato nel ledger come tentativo con costo `Unknown` senza policy dati (nulla e' partito); impatto solo statistico.
- Pin Sparky/Fake salvati ora con `maxOutputTokens` esplicito (uguale al default): se in futuro cambia il default del contratto, quelle revisioni non lo seguono.
- Fuori ownership, per il coordinatore: B2 mappa `ReasoningBudgetExhausted` negli errori di processing; rigenerare OpenAPI/client; il gestore globale risponde 500 a body JSON con membri sconosciuti (preesistente).

### Passi lato account OpenRouter (li fa l'umano, non applicabili da codice)

Fonti: docs OpenRouter su ZDR e privacy/logging (consultate il 2026-12-07).
1. Impostazioni privacy (`openrouter.ai/settings/privacy`): abilitare ZDR per ogni gruppo di modelli usato ("All other models" per Qwen), cosi' il requisito vale anche se una richiesta non porta `zdr: true`.
2. Safety Retention: scegliere esplicitamente di NON consentire gli endpoint "Safety Retention" (separatamente per Google e per gli altri). Questi endpoint possono conservare prompt e risposte di qualunque richiesta (anche non segnalata) per rilevare abusi; senza scelta, gli account self-serve li consentono. Un guardrail puo' essere piu' severo dell'account ma non piu' lasco.
3. Guardrail (workspace/organizzazione): impostare `enforce_zdr_other` (e `enforce_zdr_google`/`_openai`/`_anthropic` se usati) e `allow_safety_retention_other`/`_google` a false; il campo legacy `enforce_zdr` e' deprecato.
4. Disattivare "Training on Prompts" (modelli a pagamento e gratuiti) e lasciare il data policy filtering al piu' restrittivo.
5. Limiti residui dichiarati dalla documentazione: dal 2026-10-27 e' previsto uno screening CSAM su tutte le richieste, ZDR incluso, con possibile conservazione dei contenuti segnalati; le politiche di OpenRouter stesso sui prompt non sono dettagliate nella pagina di logging. Tool/plugin (web search) hanno retention propria: non usati da bBasket.
6. Considerare il routing regionale (`eu.openrouter.ai`) solo se il piano lo prevede (Business/Enterprise): l'URL e' modificabile dal pannello, il codice non cambia.

## Ripresa

Prossimo passo: il coordinatore integra il branch, rigenera OpenAPI e client TS, e (con autorizzazione) fa lanciare dall'admin una verifica di contratto su `qwen/qwen3.8-flash` con Off o Budget prima di riabilitare il ReceiptExtractor. Non rifare: la validazione delle combinazioni e' in `AiReasoningPolicy` (unico punto). Checklist: diff reviewed, tests recorded, secrets excluded, handoff persisted; coordinatore da notificare.

## Fix review

Base: `fc89564`. Nessuna migrazione, nessun cambio di schema DTO/OpenAPI (snapshot invariato, test OpenAPI verde). Un solo codice errore nuovo.

- M1 preflight ZDR: blocca solo con risposta definitiva, cioe' catalogo non Stale, modello presente in catalogo, lista ZDR scaricata fresca e nessun endpoint corrispondente. Il confronto accetta anche permaslug con suffisso data (`vendor/model-20261201`, `-2026-12-01`) e canonical slug (`OpenRouterDataPolicy.ModelMatches`, usato anche dall'avviso admin). In ogni altro caso la chiamata parte e OpenRouter applica `zdr:true`/`data_collection:deny`. Quando blocca scrive un warning sanitizzato (specialist, correlation id, modello). Commenti corretti.
- L1: un timeout della lista ZDR viene memorizzato (null) per `MinRefreshInterval`: le chiamate successive non aspettano di nuovo.
- L2: una chiamata cloud fallita senza che nulla sia partito (nessuna policy registrata all'invio, nessun usage/token) e' registrata `NotDispatched` / costo `NotApplicable`, senza latenza; vale per harness, probe e verifica di contratto (stesso `CompleteAsync`).
- L3: la riconciliazione deriva `VisibleOutputTokens`/`Measured=false` nello stesso update (solo se la riga non li ha e output e reasoning sono noti).
- L4: per Sparky/Fake `maxOutputTokens` accettato solo se assente o uguale al default del contratto; altrimenti **422 `max_output_tokens_not_supported`** (nuovo codice). Per i provider locali non si pinna piu' alcun budget (`maxOutputTokens` null nella selezione, `effectiveMaxOutputTokens` = default): nessuna deriva se cambia il default.
- L5: test HTTP 403 per utente non admin su `/models/verify-contract` e `/models/probe`; test 429 (`probe_in_progress`, `probe_rate_limited`) sulla verifica; log informativo con id attore, specialist e modello per probe e verify-contract (nessun segreto).

Test: mirati (Ai*, OpenRouter*, OpenApi) 118 verdi; suite completa 1220/1220, exit 0.
