# Handoff 20261202 / OR09-provider-settings-backend / subagent

- Timestamp UTC: 2026-12-02T11:45Z
- Parent session ID / task packet path: coordinator prompt "ADR-34: URL e chiave modificabili da admin, backend" plus the mid-task acceptance list (no packet file)
- Handoff file destination and transfer to coordinator: `docs/handoffs/20261202-OR09-provider-settings-backend.md` (final path, written in the worktree)
- Active lock paths / claimed UTC: none claimed by this subagent
- Autore/role: subagent
- Requested / actual model ID and effort: Sonnet 5.5, effort not exposed
- Escalation / delegation count: none / 0
- Usage metrics: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD: `feature/or-provider-settings`, `C:\source\repos\babbubba\bBasket-or-settings`, start `5a25586`, end = the commit that adds this file (`git log -1 feature/or-provider-settings`). Not pushed, not merged.
- Assigned task, R IDs, gate, owner: OR09 backend of ADR-34 (UI is a separate task); no gate touched, TASKBOARD and LATEST not touched
- Stato proposto: DONE candidate for the backend (no real OpenRouter/Sparky call was made; the key-ring drill in docker was not run, see Test)
- Handoff precedenti consultati: OR-coordinator, OR02-OR04-provider, OR03-OR06-ledger, OR08-liveprep
- Spec/ADR consultate: ADR-33, ADR-34 (new), spec 05, spec 07, deploy/release README and RUNBOOK

## Scope e risultato
Admin-editable URL, enabled flag and API key for OpenRouter and Sparky/llama.cpp, stored only in PostgreSQL (key encrypted with ASP.NET Core Data Protection). No Vault, no external service.

Criteria, one by one:

| # | Criterion | Result |
|---|---|---|
| 1 | ADR-34, ADR-33 note, AGENTS.md invariant, spec 05/07, plan, deploy README/RUNBOOK without contradictions | PASS (docs diff) |
| 2 | Additive migration `20261202103805_OrProviderSettings`, key encrypted | PASS (tests `Settings_are_saved_...`, `has-pending-model-changes` clean) |
| 3 | Precedence DB, then deploy, then default; API starts without an OpenRouter key; explicit not-configured error, no fallback | PASS (unit and HTTP tests) |
| 4 | Runtime reload without restart | PASS (`Settings_are_saved_applied_without_restart...`) |
| 5 | GET/PUT/DELETE/test with ETag, If-Match, ProblemDetails, OpenAPI Produces; write-only key | PASS |
| 6 | Independent per-provider enable; Sparky keyless sends no `Authorization` header | PASS |
| 7 | `apiKeyAction` = `keep|replace|remove|useDeployment`; per-provider reset to deploy | PASS |
| 8 | GET shows state, per-value sources, last test with time and latency | PASS |
| 9 | Catalog cache invalidated on endpoint/credential/enabled change; cost lookup, catalog, probe, ledger use the effective settings | PASS (`A_saved_change_resets_what_was_learned...`) |
| 10 | SSRF: connect-time address check, no redirects, no proxy, key only to the approved host, `AllowedHosts` from deploy only | PASS (unit tests; no real network) |
| 11 | Version fence for queued and running jobs: `provider_settings_changed` through the existing error/retry state | PASS (`Queued_and_running_jobs_fail_explicitly...`) |
| 12 | Test connection limited to `GET /key` (OpenRouter) and `GET /models` (llama.cpp); free; rate limited | PASS |
| 13 | Key never in logs, errors, OpenAPI, ToString; structured audit | PASS (log-capture test, OpenAPI scan) |
| 14 | Regression: Fake-only, Sparky-only, Sparky+OpenRouter, OpenRouter from deploy, upgrade with an empty table | PASS (`AiProviderSettingsTests`) |
| 15 | Key ring persistent across restart, Update, Backup/Restore | PASS by test and by static review of compose/scripts; the full docker drill was NOT run (see Ripresa) |

## Contratto API (congelato)
Base `/api/v1`. Policy `AiConfigurationAdmin` (account without the capability: 403; anonymous: 401). `{provider}` is `OpenRouter` or `Sparky` (case-insensitive; numbers refused). `Fake` is 400 `provider_not_configurable`. All responses are `Cache-Control: no-store`. Errors are ProblemDetails with an extra `code`. Content type `application/json`; CSRF header required on writes as for the other admin endpoints.

### `GET /admin/ai/providers/{provider}/settings`
200 `ProviderSettingsDto` and header `ETag: "{version}"`.

```
ProviderSettingsDto {
  provider: "OpenRouter" | "Sparky"
  applicable: bool            // Sparky is applicable only when the deployment runs Ai:Mode=Sparky
  url: string | null          // effective URL (no trailing slash)
  defaultUrl: string | null   // OpenRouter: https://openrouter.ai/api/v1; Sparky: null
  enabled: bool
  state: "configured" | "notConfigured" | "disabled"
  source: "database" | "deployment" | "default"          // overall
  urlSource, enabledSource, apiKeySource: "database" | "deployment" | "default"   // per value ("default" = none)
  hasApiKey: bool            // a usable key exists. The key is NEVER returned
  apiKeyUnreadable: bool     // stored key cannot be decrypted (key ring/PFX lost): re-enter it or reset
  configured: bool           // URL (and key, where required) present
  available: bool            // enabled && configured && URL host allowed
  allowedHosts: string[]     // from the deployment, read only (extra hosts beyond openrouter.ai)
  version: int64             // 0 = never overridden; also the ETag
  updatedAt: datetime | null, updatedBy: guid | null
  lastTest: { at, ok, status, httpStatus: int|null, latencyMs } | null   // memory only, cleared on every change
}
```

`state`: `disabled` when not enabled; `notConfigured` when enabled but URL or key missing (OpenRouter needs a key; Sparky does not); `configured` otherwise.

### `PUT /admin/ai/providers/{provider}/settings`
Header `If-Match: "{version}"` is mandatory (428 `if_match_required`, 400 `invalid_if_match`, 412 `settings_version_mismatch`). Body (unknown members are refused with 400 `invalid_settings`):

```
{ "url": string, "enabled": bool, "apiKeyAction": "keep"|"replace"|"remove"|"useDeployment" (default keep), "apiKey": string }
```

- `url` required, `enabled` required.
- `apiKey` is read only with `replace` (then required). With any other action it must be absent (400 `invalid_api_key`). Max length and charset are checked (no spaces or control characters); the value is never echoed.
- `keep`: leave the key as it is (when no row exists yet, the key stays the deployment one).
- `replace`: store the new key, encrypted.
- `remove`: no key (llama.cpp without authentication; for OpenRouter this makes the provider `notConfigured`).
- `useDeployment`: the key of the deployment (`openrouter-api-key`/`ai-api-key`) again.
- Changing the URL authority (scheme, host, port) while keeping the key, or using the deployment key on a destination other than the deployment's own, is refused: 422 `api_key_required`. The UI must then ask for a new key (`replace`) or `remove`.

200 returns the new `ProviderSettingsDto` and the new ETag. The change is live at once (catalog cache reset, no restart).

### `DELETE /admin/ai/providers/{provider}/settings`
`If-Match` mandatory (same codes). Drops the override; the deployment configuration applies again. Returns `ProviderSettingsDto` (`source` "deployment" or "default") and a new ETag (the row stays as a tombstone, so the version only grows).

### `POST /admin/ai/providers/{provider}/settings/test`
Rate limited: 6 per minute per user (429). Body optional: `{ "url"?: string, "apiKey"?: string }`. With no body it tests the saved effective settings and remembers the result in `lastTest`. With `url`/`apiKey` it tests that candidate without saving it and without remembering. Candidate URL on another host than the effective one needs a candidate `apiKey` (422 `api_key_required`); the stored key is never sent to another host. Request: OpenRouter `GET {url}/key`; Sparky `GET {url}/models`. No redirects.

200 `ConnectionTestDto { ok: bool, status: string, httpStatus: int|null, latencyMs: int }`. `status` is one of `ok`, `unauthorized` (401/403), `rate_limited` (429), `redirect_refused` (3xx), `http_error` (other), `unreachable`, `timeout`, `not_configured` (disabled or nothing to test, no request is made). The remote body is never returned.

### Error codes (ProblemDetails `code`)
| HTTP | code | When |
|---|---|---|
| 400 | `invalid_provider`, `provider_not_configurable` | unknown value; Fake |
| 400 | `invalid_settings`, `invalid_api_key`, `invalid_if_match` | body, key or header malformed |
| 400 | `invalid_url`, `url_too_long`, `url_scheme_not_allowed`, `url_credentials_not_allowed`, `url_query_not_allowed`, `url_path_invalid`, `url_host_not_allowed` | URL validation (OpenRouter https only; Sparky http or https with path `/v1`; no userinfo/query/fragment; host must be `openrouter.ai` or in `Ai__OpenRouter__AllowedHosts`; never private/loopback/link-local for OpenRouter) |
| 403 | `forbidden` | capability revoked between request and write |
| 409 | `provider_not_applicable` | Sparky while the deployment is not in Sparky mode |
| 412 | `settings_version_mismatch` | If-Match differs from the current version |
| 422 | `api_key_required` | key would follow a URL to another host |
| 428 | `if_match_required` | header missing |
| 429 | (rate limiter) | test called more than 6 times per minute |

The existing list `GET /admin/ai/providers` now reports `enabled`, `configured`, `available` and `reason` (`disabled` | `not_configured` | null) from the effective settings; when there is no connection the OpenRouter catalog fails internally with `provider_not_configured` without any request, and the models list simply has no OpenRouter models (use the provider `reason`). A job pinned before a change and run after it fails with `AiFailureCode.Unavailable` and detail `provider_settings_changed`; retry/reprocess uses the new settings.

OpenAPI snapshot `src/frontend/openapi/api-v1.json` and the generated client `src/frontend/src/app/api/generated` were regenerated (pure additions: `getApiV1AdminAiProvidersByProviderSettings`, `putApiV1AdminAiProvidersByProviderSettings`, `deleteApiV1AdminAiProvidersByProviderSettings`, `postApiV1AdminAiProvidersByProviderSettingsTest`; types `ProviderSettingsDto`, `SaveProviderSettings`, `TestProviderConnection`, `ConnectionTestDto`, `ConnectionTestRecordDto`, `ApiKeyActionDto`). `api:check` and `typecheck` exit 0.

## Cosa deve mostrare la UI
1. Per provider (OpenRouter sempre; Sparky solo se `applicable`): stato (`configured`/`notConfigured`/`disabled`) con motivo leggibile, non solo un colore.
2. Per URL, abilitazione e chiave la **sorgente** (database / deployment / default) con etichette chiare, e l'URL di default come suggerimento (OpenRouter).
3. Campo chiave **write-only**: mai pre-compilato, mostra solo «presente / assente» (`hasApiKey`); scelta esplicita tra Mantieni, Sostituisci (campo password), Rimuovi (nota: llama.cpp senza autenticazione), Usa quella del deploy. Se `apiKeyUnreadable`, avviso che la chiave salvata non è più leggibile e va reinserita o va usato «Ripristina deploy».
4. Avviso quando l'utente cambia host dell'URL: la chiave non viene portata sul nuovo host (422 `api_key_required`), quindi serve inserirne una nuova o rimuoverla.
5. Host consentiti (`allowedHosts`) come aiuto per l'URL OpenRouter; messaggi per ogni codice di errore URL (tabella sopra) senza mostrare mai il valore della chiave.
6. Pulsante «Prova connessione» (usa i valori nel form senza salvare, oppure quelli salvati), con esito (`status` tradotto), HTTP status e latenza; gestione del 429 (attendere). L'ultimo test salvato (`lastTest`: data, esito, latenza) resta visibile finché non cambiano le impostazioni.
7. Pulsante «Ripristina deploy» per provider (con conferma), che usa `DELETE` e If-Match.
8. Concorrenza: inviare `If-Match` con l'ETag della GET; su 412 ricaricare e mostrare cosa è cambiato; su 428/400 considerarlo un bug del client.
9. Avviso dopo il salvataggio: i job in coda o in corso per quel provider falliscono con `provider_settings_changed` e vanno rielaborati.
10. Visibilità: pagina riservata a `AiConfigurationAdmin` (403 per gli altri); nessun valore di chiave nei log del browser, nel DOM dopo l'invio o nello stato di Angular (azzerare il campo subito dopo il PUT).
11. Elenco provider esistente (`/admin/ai/providers`) e pagina di selezione modelli: gestire il caso OpenRouter abilitato ma `notConfigured` (nessun modello disponibile, motivo `not_configured`).

## Modifiche
- `src/backend/bBasket.Infrastructure/Ai/`: `AiProviderSettings.cs` (effective settings, URL rules, key protector, snapshot cache with DB-failure fallback), `AiProviderSettingsStore.cs` (view, save, reset, tester, audit log, guard), `AiDeployment.cs` (OpenRouter enabled without key and Sparky without URL no longer stop the start; `Ai:Sparky:AllowedHosts`, `Ai:OpenRouter:AllowedHosts`; connect-time address check), `AiRegistration.cs` (DI, transports, router with settings), `AiConfigurationStore.cs` (state from settings, pin fence), `AiHarness.cs` (`provider_settings_changed`), `OpenRouterCatalog.cs`/`OpenRouterProvider.cs`/`OpenRouterAccount.cs` (resolver-based connection), `AiProviders.cs` (`NoPlaceholderAuthHandler`).
- `src/backend/bBasket.Api/Ai/AiProviderSettingsEndpoints.cs`, `Program.cs` (routes, rate limit policy `basket-ai-provider-test`).
- Migration `20261202103805_OrProviderSettings` (+ Designer, model snapshot): creates `processing.ai_provider_settings` only (provider PK, `overridden`, `base_url`, `enabled`, `api_key_mode` in deployment|database|none, `api_key_protected`, `version`, `updated_by` FK to users, `updated_at`, check constraints). Additive; no change to existing tables.
- Contract: OpenAPI snapshot and generated TS client (additions only).
- Docs: ADR-34 and ADR-33 note, `AGENTS.md` invariant, spec 05 and 07, OPENROUTER plan notes, `deploy/release/README.md` (precedence, allowed hosts, keyless Sparky, key ring), `deploy/release/RUNBOOK-aggiornamento.md` (migration, rollback, key-ring drill).
- Tests: `tests/bBasket.Api.Tests/AiProviderSettingsTests.cs` (new, 67 cases), `OpenRouterTests.cs` (enabled-without-key now means "not available", malformed key still throws), `IdentityHttpTests.cs` (certificate path/password visible to the key-ring test).
- Decisions: tombstone row on reset (versions never repeat); the pin fence records only providers used by the pinned specialists; the snapshot is memory-cached and reloaded after every save (a direct SQL edit needs an API restart).
- Consumer to update: the UI (new client functions above). Existing consumers unchanged.

## Key ring: verifica e drill
Verified (static review plus test): `compose.yaml` (root and `deploy/release`) mounts the named volume `data-protection` at `/app/data-protection` and passes the PFX and its password as secrets; `Backup-BBasket.ps1` and `Restore-BBasket.ps1` include the `data-protection` volume and the private folder (`BBasket.Common.ps1` `$script:DataVolumes`); `Update-BBasket.ps1` takes a backup first and never removes volumes. No script or compose change was needed. Without the Data Protection settings the host uses an ephemeral ring and has no private endpoints at all, so the panel cannot be reached in that mode. Cheap tests: `The_key_ring_is_persistent_certificate_protected_and_readable_after_a_restart` (not ephemeral, key files certificate-encrypted, a new provider over the same directory and PFX decrypts the stored value, the ephemeral ring cannot).

Drill for another agent (isolated project, fake key only):
1. Save OpenRouter (default URL, enabled, `replace` with a fake key) via PUT; GET shows `hasApiKey=true`, `apiKeySource=database`.
2. `docker compose restart api`; GET: `hasApiKey=true`, `apiKeyUnreadable=false`.
3. `Backup-BBasket.ps1`, then `Restore-BBasket.ps1 -Confirm` on a separate project/private folder; same GET.
4. `Update-BBasket.ps1 -SkipPull` to the same version; same GET.
5. Negative control: restore the database into a stack with a new PFX/empty `data-protection` volume; expect `apiKeyUnreadable=true` and `hasApiKey=false` (never the deployment key). Then DELETE (reset).
Risk: replacing the PFX or deleting the `data-protection` volume makes stored keys unreadable (sessions are lost too); the panel reports it and the key must be re-entered.

## Test ed evidenze
Run from outside the repo (global.json asks for SDK 10.0.404, installed 10.0.403) with `-p:NoWarn=NU1507 -p:TreatWarningsAsErrors=false`; PostgreSQL 18.7 ephemeral container on 127.0.0.1:55460 via `BBASKET_TEST_POSTGRES`.

| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| `dotnet test tests/bBasket.Api.Tests --filter FullyQualifiedName~AiProviderSettings` | .NET 10.0.403, PostgreSQL 18.7 | 0 | 67 passed | new tests |
| `dotnet test tests/bBasket.Api.Tests` (full) | same | 0 | 614 passed, 0 failed, 0 skipped | console |
| `dotnet-ef migrations has-pending-model-changes` (Infrastructure, startup Api) | EF tool 10.x | 0 | "No changes have been made to the model since the last migration." | console |
| `dotnet build tests/integration/bBasket.Processing.Probe` | same | 0 | 0 errors | console |
| `npm run api:generate`, `api:check`, `typecheck` | Node 26 (temporary node_modules junction, removed) | 0 / 0 / 0 | client in sync | git diff |

Not run: real OpenRouter/Sparky calls (none authorized), docker drill of key ring/Update/Restore (steps above, not executed in this task), browser UI (out of scope), `tests/smoke` compose smoke. Live vs fake: everything is fake/stub.

## Blocchi/rischi
- SDK mismatch (10.0.404 required, 10.0.403 installed): worked around by running from outside the repo; not a repo change.
- A direct SQL change of `ai_provider_settings` is not seen until the API restarts (the panel path applies immediately). Documented in the runbook.
- Settings are cached per process; with several API instances a change is seen by the other instances only after restart. The deployment is single-API today.
- The last-test record is in memory (lost on restart) by design.
- Test container `bbasket-orsettings-pg` was removed at the end of the run.
- No conflicts with other tasks known; the UI worktree (`bBasket-orui`) will need to merge the regenerated client.

## Ripresa
Next atomic step: UI task builds the provider settings page on the regenerated client (list above), then the coordinator decides on merge to `dev` and runs the docker key-ring drill (steps above) on an isolated project. Do not redo: backend, migration, OpenAPI regeneration. Checklist: diff reviewed, tests recorded, secrets excluded (only fake keys), handoff persisted, coordinator to be notified. The coordinator updates TASKBOARD and LATEST; this subagent did not.

## Security fixes (revisione di sicurezza su 97fc842)
Branch `feature/or-settings-sec` (worktree `bBasket-or-settings-sec`), base `97fc842`. **Contratto API invariato**: stessi percorsi, DTO, codici e ETag; OpenAPI e client TS non rigenerati. Cambiano solo regole di validazione interne (stessi codici `api_key_required`, `url_scheme_not_allowed`, `url_host_not_allowed`).

| # | Finding | Correzione | Test |
|---|---|---|---|
| 1 | `keep` con destinazione precedente nulla inviava la chiave del deploy a un host arbitrario | `AiProviderSettingsStore.SaveAsync`: con `keep` se esiste una chiave (deploy o database) e l'authority precedente è nulla o diversa, 422 `api_key_required`; `useDeployment` idem (già richiedeva l'URL del deploy) | `A_key_never_follows_a_new_host_even_without_a_previous_url_or_when_it_cannot_be_read` |
| 2 | La chiave cifrata non decifrabile seguiva il cambio host | "chiave presente" deriva da `KeySource` (modalità database/ciphertext presente, o chiave del deploy), non dal valore decifrato | stesso test (store con altro key ring) |
| 3 | `TryNormalize` accettava http per Sparky ignorando `Sparky:AllowPrivateHttp` | `AiProviderUrl.IsSchemeAllowed`, flag letto da `AiDeployment.SparkyAllowPrivateHttp`; applicato anche agli URL salvati (`UrlAllowed`) | `Panel_urls_for_sparky_follow_the_deployment_http_flag...` |
| 4 | Sparky da pannello poteva usare loopback | URL: `localhost`, `*.localhost`, indirizzi loopback e IPv4-mapped rifiutati (`url_host_not_allowed`); connessione: `AiDeployment.PrivateConnector(loopbackHost)` ammette loopback solo per l'host dell'endpoint del deploy (transport Sparky e test di connessione). README/runbook raccomandano `Ai__Sparky__AllowedHosts` | stesso test + `The_sparky_transport_reaches_loopback_only_for_the_host_of_the_deployment_endpoint` |
| 5 | `IsPublic` accettava IPv6 con IPv4 incorporato | negati `::/96`, `64:ff9b::/96`, `64:ff9b:1::/48`, `2002::/16`, `2001::/32`, `2001:db8::/32`, `100::/64` | `Only_globally_routable_addresses_count_as_public` (11 casi nuovi) |
| 6 | Race del version fence tra controllo e chiamata | `AiRequest.SettingsVersion` (versione registrata nel pin e verificata dall'harness); `AiProviderConnection.Version`; `OpenRouterProvider` e router Sparky confrontano con la versione della connessione che stanno per usare e rifiutano con `provider_settings_changed` senza inviare nulla | `A_provider_refuses_a_call_pinned_with_another_settings_version...` e la fase "Race" di `Queued_and_running_jobs_fail_explicitly...` |
| 7 | Errore di lettura DB ricadeva sul deploy | `AiProviderSettings.CurrentSnapshot`: errore diverso da 42P01 = provider configurabili non configurati (versioni mantenute, riprova entro breve); solo tabella mancante (42P01 anche annidato) usa il deploy | `An_unreadable_database_treats_the_configurable_providers_as_not_configured...` |

Effetti per chi installa: con `Ai__Sparky__AllowPrivateHttp` assente un URL `http` salvato dal pannello non è più utilizzabile (stato non configurato, `url` resta visibile); un URL salvato su loopback idem. Il test di connessione e le chiamate reali applicano le stesse regole.
