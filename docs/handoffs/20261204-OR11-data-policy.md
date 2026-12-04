# Handoff 20261204 / OR11 (issue #2 punto 3) / coordinatore

- Timestamp UTC: 2026-12-04
- Parent session ID / task packet path: sessione Claude Code locale (coordinatore unico per OR11); scope = issue [#2](https://github.com/babbubba/bBasket/issues/2) punto 3, nessun packet separato
- Handoff file destination and transfer to coordinator (source + canonical path): `docs/handoffs/20261204-OR11-data-policy.md`
- Active lock paths / claimed UTC: nessuno (branch dedicato, non integrato)
- Autore/role (coordinator/subagent): coordinatore, esecuzione diretta senza subagenti (richiesto esplicitamente dal committente per questa attività)
- Requested / actual model ID and effort: Unknown / claude-sonnet-5-5, effort Unknown
- Escalation / delegation count: nessuna / 0
- Usage metrics: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD: `feature/or11-data-policy` (worktree `C:\source\repos\babbubba\bBasket-or11`) da `origin/dev` `ead6832`; HEAD finale nel commit di questa attività
- Assigned task, R IDs, gate, owner: OR11 = issue #2 punto 3; gate OR-G2/OR-G3/OR-G4 restano BLOCKED (nessuna chiamata live)
- Stato proposto: DONE candidate (REVIEW fino all'integrazione; live NOT RUN)
- Handoff precedenti consultati: OR10 (`20261202-OR10-issue2-error-reason.md`), LATEST, TASKBOARD
- Spec/ADR: ADR-33, ADR-34, nuovo **ADR-35**; `AGENTS.md` (invariante privacy), `docs/spec/05-ai-harness.md`, `docs/spec/07-api-ui.md`

## Scope e risultato
Policy di conservazione dei dati di OpenRouter configurabile da Admin AI → Provider → OpenRouter. Non-scope: Sparky, nuovi provider, chiamate OpenRouter reali, aggiornamento dell'ambiente personale, merge su `dev`.

| Criterio | Esito | Prova |
|---|---|---|
| Protetta (default): `data_collection: "deny"`, `zdr: true`; permissiva: `allow`/`false`; entrambe `allow_fallbacks: false`, `require_parameters: true` (e `sort: price`) | PASS | `OpenRouterDataModeTests.The_body_carries_deny_and_zdr_by_default...`, `AiUsageLedgerTests.A_real_openrouter_call_stores_the_policy_its_request_carried` (corpo reale della richiesta) |
| Persistenza + migrazione EF con default sicuro | PASS | `20261204001701_OrDataPolicy`; drill di upgrade da `OrProviderSettings` con righe esistenti → `data_mode='protected'`, versione invariata (vedi tabella); `The_schema_defaults_to_protected_and_only_openrouter_can_leave_it` (default di colonna, CHECK) |
| Solo `AiConfigurationAdmin`, consenso esplicito per il rilassamento | PASS | `The_data_policy_is_protected_by_default_needs_an_acknowledgement_to_relax_and_only_for_the_administrator` (403 non admin, 422 `data_mode_ack_required`, 400 valori non validi, nulla cambia) |
| Audit | PASS | `A_data_policy_change_bumps_the_job_fence_is_audited_...` (utente, istante, `protected -> permissive`, valori effettivi, mai la chiave; reset registrato) |
| Versionamento e fence dei job | PASS | stesso test: `ProviderSettingsCurrent` falso per lo snapshot pinnato prima; `OpenRouterProvider` usa la policy dell'istantanea di connessione già confrontata col pin (`A_call_that_is_never_sent_records_no_policy`) |
| Routing e avviso ZDR | PASS | `The_zdr_advisory_follows_the_mode...`, `The_listing_does_not_fetch_the_zdr_list_in_the_permissive_mode...` (`:free` non segnalato in permissiva, ZDR non scaricato) |
| OpenAPI e client TypeScript | PASS | `openapi/api-v1.json` riesportato (8 differenze attese, `servers` invariato), `npm run api:generate`/`api:check` exit 0 |
| UI coerente col tema, avviso sulle conseguenze | PASS (browser su mock) | fieldset «Conservazione dei dati», avviso, casella di conferma obbligatoria, riga «Policy sui dati», avviso persistente se permissiva, colonna «Policy dati» nelle chiamate recenti. Verificato in browser: desktop scuro (conferma mancante → errore e nessuna richiesta, poi salvataggio con payload `dataMode`+`acknowledgeDataMode`), mobile 375 px tema chiaro |
| Policy applicata nel ledger | PASS | colonna `ai_usage_calls.data_policy` (CHECK), `The_policy_the_provider_applied_is_recorded_for_openrouter_only...`; esposta in `GET /admin/ai/usage/calls` |
| ADR-35 e invarianti | PASS | `docs/adr/DECISIONS.md`, `AGENTS.md`, spec 05/07, `deploy/release/README.md`, nota nel piano OR |
| Nessuna chiamata OpenRouter a pagamento, nessuna nuova dipendenza | PASS | solo stub HTTP; `package.json`/`*.csproj` non modificati |

## Modifiche
- `Ai/AiTypes.cs`: `AiDataMode`, `AiDataModes` (nomi stabili, `deny/allow`, `zdr`), `AiUsageMetadata.DataPolicy`.
- `Ai/AiProviderSettings.cs`: `AiProviderSettingsRow.DataMode` (default `protected`), `AiProviderEffective.DataMode`, `AiProviderConnection.DataMode`; valore sconosciuto o Sparky → protetta; tombstone → protetta.
- `Ai/AiProviderSettingsStore.cs`: `dataMode`/`acknowledgeDataMode` nel salvataggio (422 `data_mode_ack_required`, 400 `data_mode_not_supported` per Sparky), `DataMode`/`DataModeSource` nella vista, reset → protetta, log di audit (evento 7102 per il cambio).
- `Ai/OpenRouterProvider.cs`: `BuildBody(request, mode)`; la policy del corpo viene dall'istantanea di connessione verificata dal fence; `WithPolicy` la imprime su ogni risultato dispatchato.
- `Ai/AiUsageLedger.cs`, `Ai/AiRegistration.cs`: colonna `data_policy`, `data_mode` + CHECK.
- `Ai/OpenRouterCatalog.cs`, `Ai/AiConfigurationStore.cs`: `Evaluate(..., mode)` (permissiva → `Unknown`/`data_policy_permissive`), elenco ZDR non scaricato in permissiva.
- `Api/Ai/AiProviderSettingsEndpoints.cs` (DTO `ProviderDataPolicyDto`; il nome `DataPolicyDto` è già usato da OR10 e OpenAPI li fonderebbe), `Api/Ai/AiUsageEndpoints.cs` (`dataPolicy`).
- Migrazione `Persistence/Migrations/20261204001701_OrDataPolicy` (+ Designer, snapshot): 2 `AddColumn` e 2 `AddCheckConstraint`, additiva, Down simmetrico.
- Frontend: `admin/ai-provider-card.{ts,html,css}`, `admin/ai-usage.html`, `admin/ai-admin.ts` (testo dell'avviso), OpenAPI e client generato.
- Test: `OpenRouterDataModeTests.cs` (nuovo, 7), `AiProviderSettingsTests.cs` (+3 DB/HTTP), `AiUsageLedgerTests.cs` (+2).
- Docs: ADR-35, note su ADR-33/34, `AGENTS.md`, spec 05/07, README di rilascio, piano OR, TASKBOARD (riga OR11), LATEST.
- Contratti modificati: `PUT/GET /admin/ai/providers/{provider}/settings` (campi additivi e opzionali: i client esistenti continuano a funzionare), `GET /admin/ai/usage/calls` (`dataPolicy`).

## Test ed evidenze
| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| `dotnet test tests/bBasket.Api.Tests` (suite completa) | SDK 10.0.403 locale (global.json chiede 10.0.404: modifica locale non committata, `skip-worktree`, ripristinata), PostgreSQL 18.7 effimero in container privato `bbasket-or11-test-pg`, `-p:NoWarn=NU1507` (fonti NuGet locali) | 0 | PASS | 654/654, 0 ignorati (642 su `dev` + 12 nuovi) |
| Test mirati OR11 (`OpenRouterDataModeTests`, `AiProviderSettings*`, `AiUsageLedgerTests`) prima della suite | idem | 0 | PASS | 104/104, nessuno ignorato (i test con DB sono girati) |
| Dopo il merge di `origin/dev` (X4): `dotnet test tests/bBasket.Api.Tests` completa | come sopra | 0 | PASS | 741/741, 0 ignorati; `typecheck`, `lint` (con `routes:check`), `build`, `api:generate`/`api:check` exit 0 |
| `dotnet ef migrations add OrDataPolicy` | dotnet-ef 10.0.15 | 0 | PASS | Up/Down controllati a mano; rigenerata dopo il merge come `20261204112413_OrDataPolicy` |
| Upgrade drill: DB scratch migrato a `OrProviderSettings`, righe `OpenRouter` v7 / `Sparky` tombstone v2 e una riga ledger inserite, poi `dotnet ef database update` | PostgreSQL 18.7 | 0 | PASS | `data_mode='protected'` su entrambe, versioni invariate, `data_policy` null sul ledger; DB scartato |
| `npm run api:generate` / `api:check` / `typecheck` / `lint` / `build` | node 26.13.0 | 0/0/0/0/0 | PASS | — |
| Browser su mock (server Node temporaneo non committato, API simulata) | pannello integrato, desktop scuro e 375 px chiaro | — | PASS | richiesta `PUT` osservata: `dataMode: "permissive"`, `acknowledgeDataMode: true`; errore di conferma senza richiesta |
| Stack reale (Compose/API reale) e live OpenRouter | — | — | NOT RUN | la UI è provata contro un mock che replica il contratto; nessuna chiave né autorizzazione di spesa (OR-G2/G4 BLOCKED) |

## Integrazione su dev (2026-12-04, autorizzata dal committente)
X4 era già su `dev` (`85192da`, con `X4Retailers`, `X4PrintedMerchantKey`, `X4PrintedHandleStoreSearch`); EV no. Merge di `origin/dev` nel branch: conflitti solo in `ai-provider-card.ts` (X4 ha rinominato `ReceiptClient` in `ApiClient`, usato ora) e nell'indice del client generato (preso da `dev` e rigenerato). Migrazione **rigenerata** come `20261204112413_OrDataPolicy` (la vecchia `20261204001701_OrDataPolicy` è stata rimossa, snapshot ripartito da `dev`): `Up()` contiene solo i 2 `AddColumn` e i 2 `AddCheckConstraint`. OpenAPI riesportato dal codice unito: identico al documento unito (0 differenze), `api:generate`/`api:check` exit 0. Suite backend e controlli frontend rieseguiti sul merge (tabella sotto). **EV**: quando entrerà, dovrà rigenerare la propria migrazione (`EvAmountAssociation`, timestamp precedente a `OrDataPolicy`) e lo snapshot sopra `dev`, e riesportare OpenAPI/client.

## Blocchi/rischi
- **(Superato dall'integrazione sopra) Integrazione e migrazioni (X4, EV).** `origin/dev` termina a `20261202103805_OrProviderSettings`. X4 aggiunge `20261202234549_X4Retailers` e `20261203042212_X4PrintedMerchantKey`, EV `20261203215749_EvAmountAssociation`; tutte toccano `BasketDbContextModelSnapshot.cs`, quindi l'integrazione darà conflitto sullo snapshot e il Designer di `OrDataPolicy` (che contiene il modello completo) sarà stantio. Il timestamp `20261204001701` è successivo a tutte, ma chi entra dopo deve rigenerare. **Procedura per chi integra per secondo:** (1) rebase/merge su `dev` aggiornato; (2) `git rm` di `20261204001701_OrDataPolicy.cs` e `.Designer.cs` e ripristino dello snapshot di `dev`; (3) `dotnet ef migrations add OrDataPolicy --project src/backend/bBasket.Infrastructure --startup-project src/backend/bBasket.Api --output-dir Persistence/Migrations`; (4) verificare che `Up()` contenga solo `AddColumn data_policy` (ledger), `AddColumn data_mode` (default `protected`) e i due `AddCheckConstraint` (`ck_ai_usage_calls_data_policy`, `ck_ai_provider_settings_data_mode`) e nient'altro; (5) rieseguire i test mirati e il drill di upgrade. Lo stesso vale per `openapi/api-v1.json` e il client generato: rigenerare dopo l'ultimo merge (`api:generate`, `api:check`).
- Conflitti attesi minori: `docs/execution/TASKBOARD.md` e `docs/handoffs/LATEST.md` (X4 li modifica), `AGENTS.md` (modificato nel worktree principale), `Program.cs` e i file Api di X4 non sono toccati da OR11.
- `data_policy` resta null se il chiamante annulla o va in timeout dopo l'invio ma prima di una risposta o di un errore di trasporto osservato; in quel caso l'esito del ledger è comunque `Unknown`/`Interrupted`.
- In permissiva la compatibilità del modello con i parametri richiesti non è verificata in anticipo (l'elenco ZDR non è pertinente e non esiste un elenco completo degli endpoint tra i metadati già usati): si scopre alla prima chiamata e un rifiuto resta `NoCompliantEndpoint` (OR10).
- Il rilevamento di `NoCompliantEndpoint` dipende ancora dal testo del messaggio OpenRouter (rischio ereditato da OR10).
- Il fence fa fallire con `provider_settings_changed` anche i job accodati quando si passa da permissiva a protetta (scelta conservativa, coerente con ADR-34).
- ZDR/`data_collection` sono dichiarazioni di OpenRouter, non garanzie legali: ADR-35 lo dichiara.
- Ambiente: SDK locale 10.0.403 vs pin 10.0.404 e fonti NuGet duplicate (NU1507): aggirati solo localmente, CI (SDK pinnato) verifica.

## Ripresa
Prossimo: integrazione su `dev` **solo con autorizzazione** e dopo X4/EV (procedura sopra); poi CI e aggiornamento dell'ambiente personale (RUNBOOK-aggiornamento, autorizzazione separata: la migrazione è additiva e il default è protetto, quindi nessun cambio di comportamento al primo avvio). Con una chiave dedicata e autorizzazione di spesa, un probe breve di un modello `:free` in permissiva chiuderebbe la verifica live (rientra in OR-G2/OR-G4). Da non rifare: OR10 (P1/P2), UI, ADR-35. Checklist: diff reviewed, tests recorded, secrets excluded, handoff persisted. Container di test `bbasket-or11-test-pg` (porta 54711) e worktree `bBasket-or11` vanno rimossi a chiusura (`docker rm -f bbasket-or11-test-pg`, `git worktree remove`).

## OR11-fix (2026-12-04, subagente)

- Autore/ruolo: subagente OR11-fix (assegnato dal coordinatore); modello effettivo claude-opus-5-5, effort Unknown; escalation 0; usage NOT AVAILABLE.
- Branch/worktree: `fix/or11-review` in `C:\source\repos\babbubba\bBasket-evE`, da `origin/dev` `96adc4a`. Commit: `78a4412` (fix backend), `c9071a1` (fix frontend), `a910c3b` (test), più il commit docs di questa sezione. Nessuna migrazione: nessuna tabella o colonna nuova.
- Input: [decisioni del coordinatore](../reviews/20261204-OR11-decisions.md), [review architettura](../reviews/20261204-OR11-review-architecture.md), [review sicurezza](../reviews/20261204-OR11-review-security.md) (committate con questo lavoro). TASKBOARD e LATEST non toccati.

| Decisione | Modifica | Prova |
|---|---|---|
| M1: istantanea non aggiornata dopo il commit | `AiProviderSettingsStore`: righe lette sotto l'advisory lock (non tracciate) più la riga scritta; commit con `CancellationToken.None` (`CommitAsync`); dopo il commit `Publish` applica quelle righe con `AiProviderSettings.ApplyCommitted` (nessun accesso al DB, nessun token). Un errore del commit o dell'applicazione chiama `Invalidate()`: l'istantanea scade e la lettura successiva ricarica dal DB (la revisione continua, la cache Sparky non riusa client vecchi). `ApplyCommitted` non riporta mai indietro la versione di un provider (due salvataggi applicati fuori ordine). Una ricarica dal DB che cambia versione notifica `Changed` come un salvataggio. | `A_committed_policy_change_is_applied_even_when_the_request_is_cancelled_or_fails_after_the_commit` (interceptor EF dopo il commit: annullamento, poi chiamata OpenRouter `deny`/`zdr:true` e GET con la nuova versione; errore riportato dal commit, poi ricarica dal DB con la policy committata). Con il vecchio `ApplyAsync(token)` il test fallisce con `OperationCanceledException` (controllo per mutazione) |
| Audit dopo il commit | 7101/7102 scritti subito dopo il commit, prima dell'applicazione; commit con esito incerto: Warning 7104 con il cambio tentato; ogni caricamento dal DB con OpenRouter permissiva: Warning 7103 (`AiProviderSettings.WarnIfPermissive`), e le impostazioni sono caricate all'avvio da `AiDataPolicyStartupCheck` (hosted service, fuori dal percorso di avvio). Tabella durevole: non fatta (decisione) | stesso test: righe 7102, 7104 e 7103 nei log catturati |
| M2: `data_policy` nullo su timeout/annullamento dopo l'invio | `AiDispatchTrace` su `AiRequest.Trace`: `OpenRouterProvider` la imposta subito prima di `SendAsync` dalla stessa istantanea di connessione del corpo; `AiHarness` e `AiModelProbe` la passano a `CompleteAsync`/`AbortAsync`; `FinishAsync` scrive la policy inviata (fallback: quella sul risultato) solo se la chiamata è partita | `Pinned_jobs_are_fenced_across_a_mode_change_and_the_ledger_keeps_the_policy_of_a_call_cut_by_the_job_deadline` (provider bloccato oltre la scadenza del job: `Unknown`/`Timeout`/`permissive`); `A_call_cancelled_after_it_left_records_the_policy_it_was_sent_with_and_a_call_never_sent_records_none`. Senza la traccia entrambi falliscono (mutazione) |
| Proprietà JSON duplicate | `AiProviderSettingsEndpoints.StrictBodyJson`: opzioni dell'app con `AllowDuplicateProperties = false` per PUT e test di connessione → 400 `invalid_settings` | asserzione aggiunta a `The_data_policy_is_protected_by_default_...` (`acknowledgeDataMode` ripetuto) |
| Catalogo errori frontend | `ai-provider-card.ts`: `explainProblem` + `ProblemContext` (host consentiti, 412 con ricarica, 429 del test); resta locale solo `FIELD_BY_CODE`. `problems.ts`: sezione «Amministrazione AI» con i codici del provider | `lint`, `typecheck`, `build` |
| Accessibilità card | nessun `role="radiogroup"`, nessun `aria-label` sui radio (nome = etichetta); suggerimenti con `aria-describedby` (testo nascosto al nome, letto come descrizione); casella di conferma descritta da `data-warning-{provider}` | revisione del template; browser NOT RUN (vedi sotto) |
| Test mancanti (c), (d) | (c) `Calls_expose_the_data_policy_each_openrouter_call_was_sent_with`; (d) fence end-to-end con router e provider reali via `RunReservedAsync` (stesso percorso di `RunForJobAsync` dopo la risoluzione del pin) nel test M2 sopra | suite |
| INFO processo singolo, INFO avviso ai proprietari | documentati in ADR-35 (assunto di un solo processo API; avviso accettato per l'installazione personale, resta OR-G4) | — |

### Comandi
| Comando | Ambiente | Exit | Esito |
|---|---|---|---|
| `dotnet build src/backend/bBasket.sln` | container `mcr.microsoft.com/dotnet/sdk:10.0.404`, PostgreSQL 18.7 effimero `bbasket-x4-test-pg` | 0 | 0 warning, 0 errori |
| `dotnet test tests/bBasket.Api.Tests --filter AiProviderSettings\|AiUsage\|OpenRouterDataMode\|AiModelProbe\|AiHarness` | idem | 0 | 130/130 |
| Controlli per mutazione (ledger senza traccia; vecchia rilettura col token) | idem | 1 atteso | i nuovi test falliscono, poi codice ripristinato |
| `dotnet test tests/bBasket.Api.Tests` (suite completa) | idem | 0 | 1090 passati, 1 ignorato, 1091 totali |
| `npm ci`, `api:check`, `lint` (con `routes:check`), `typecheck`, `build` in `src/frontend` | node locale | 0/0/0/0/0 | contratto API invariato: `api:generate` non necessario |
| Browser desktop/mobile | — | — | NOT RUN: nessuno stack in esecuzione in questo worktree; la modifica UI è solo di attributi ARIA e di testi, coperta da typecheck/build |

### Rischi residui
- Una riga `Pending` lasciata da un crash del processo durante la chiamata resta senza policy (diventa `Unknown`/`Interrupted`).
- Commit con esito incerto: la risposta è un errore anche se il cambio può essere attivo; il processo ricarica dal DB e il log 7104/7103 lo dice, ma l'amministratore deve ricaricare il pannello.
- Un solo processo API (ADR-35): con repliche o worker separati serve polling/`LISTEN/NOTIFY`.
- Audit solo nei log (rotazione `json-file`, persi alla ricreazione del container): tabella durevole rinviata per decisione.
- Live OpenRouter e stack reale NOT RUN (OR-G2/OR-G4 restano BLOCKED).

### Ripresa
Review del coordinatore e integrazione di `fix/or11-review` su `dev` secondo WORKFLOW (solo con autorizzazione), poi release v0.1.0-beta.3. Checklist: diff rivisto, test registrati, segreti esclusi (scansione del diff), handoff persistito.
