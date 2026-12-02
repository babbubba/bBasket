# ADR register — baseline 3.4 consolidata

Decisioni funzionali approvate dal committente 2026-11-29 (C-01…04 e 12 risposte). Accepted = vincolo progettuale, non prova di implementazione. Accepted direction = direzione fissata, dettaglio tecnico da verificare. Proposed default = scelta reversibile raccomandata, Codex può adottarla e documentarla entro i vincoli. Technical validation = verificare in M0, non riproporre domande funzionali già risolte. Cambi sostanziali richiedono approvazione; dettagli tecnici non bloccano per approvazione rituale. Nessun gate passato.

| ADR | Status | Decision / rationale | Dettaglio o verifica residua |
|---|---|---|---|
| ADR-01 | Accepted direction | Angular+Ionic+Capacitor, web desktop, APK Android, iOS futuro; reuse stack | version matrix, real device |
| ADR-02 | Accepted direction | .NET 10 modular monolith + EF/Postgres; no microservices | versions/mapping |
| ADR-03 | Accepted | shared catalog/pricing global, private workspace; no copies | physical constraints |
| ADR-04 | Accepted | single harness four specialists + deterministic orchestrator; no autonomous multi-agent | per-specialist smoke; comparative A/B/C optional |
| ADR-05 | Proposed default | lightweight OpenAI-compatible adapter; no MAF/tools by default | capability probe; optional only if real benefit |
| ADR-06 | Accepted | immutable originals retained indefinitely until explicit authorized deletion; filesystem abstraction | staging/raw TTL, restore/purge procedure |
| ADR-07 | Accepted | Quartz.NET 4.x stable compatible + PostgreSQL AdoJobStore, single scheduler, one AI inference at a time; no custom queue/lease; business state/idempotency/generation retained | M0 pin, T10 persistent recovery/commit-schedule gap/retry proof |
| ADR-08 | Accepted | rapid review anomaly-first, one explicit confirm; admin-curator approval may be contextual, audited | UX smoke and access |
| ADR-09 | Accepted C-02 | independent draft and immutable published revision; stable line identity/lineage | FK/transaction tests |
| ADR-10 | Accepted C-01 | ASP.NET Core Identity, pre-provisioned accounts, distinct grants, no signup | standard web/mobile session transport, HTTPS/device, CSRF/CORS |
| ADR-11 | Accepted C-04 | authorized private contribution source, curated global catalog; general price opt-in revocable default off | transaction/revoke policy details |
| ADR-12 | Accepted C-03 | canonical ledger, raw evidence, counted/included/unknown, decimal strings, exact normal confirmation | decimal scale/rounding technical default, tests |
| ADR-13 | Technical validation | model/capability, image/job budgets, versions, small annotated pilot | actual M0, no statistical benchmark gate |
| ADR-14 | Accepted | Slice 01 only; no public account, inventory/store release, cloud | scope guard |
| ADR-15 | Accepted direction | G0a/G0b split; scoped fake/manual exception explicit, G4/G5 parallel | evidence; no repeated approval for routine milestone |
| ADR-16 | Accepted direction | typed price bases, attribution/snapshot, multi-basis nutrition, global DTO allowlists | schema details |
| ADR-17 | Proposed default | feature-level contract freeze/additive migrations, single worker | M0 ERD/lock owner |
| ADR-18 | Accepted direction | future cloud readiness checklist only | deferred |
| ADR-19 | Accepted direction | verified alias recovers valid known format, private pending reuse; review conflict | provenance and A/B user test |
| ADR-20 | Accepted | automatic deterministic price publish after validated acquisition and general opt-in; pending/revoke/backfill; no curator per price | rule version, idempotency and revoke |
| ADR-21 | Accepted direction | curator sanitized review only, no tenant impersonation; distinct AI admin | security matrix |
| ADR-22 | Accepted direction | Italy/EUR pilot, currency explicit, no FX | rounding/detail |
| ADR-23 | Accepted | local Docker Compose, backend only remote Sparky private; no VPS/public deploy | reachability, authorization, network/device |
| ADR-24 | Accepted | essential Italian taxonomy seed, expand via AI proposals and validation | seed names/synonyms |
| ADR-25 | Accepted | modern Ionic mobile-first, light/dark system default + override; APK directly installable | design tokens, actual APK |
| ADR-26 | Accepted | admin panel independent model per specialist, backend provider/allowlist, no secrets exposed, immutable version snapshot | capability validation, job pinning, secure role |
| ADR-27 | Accepted | lean risk-based testing, first working vertical, no excessive benchmark/suite; essential security/accounting/data checks remain | select small fixture pilot and regression plan |
| ADR-28 | Accepted | Codex autonomy per milestone; stop only real blocker/material decision or unauthorized operation; persistent handoffs | prompt authorizes actions; final user acceptance |
| ADR-29 | Accepted | main stable, dev integration, feature branches for parallel work | integrate docs/branch setup only after explicit authorization |
| ADR-30 | Accepted direction | Vision-first Qwen 3.5 vision candidato primario su Sparky; no OCR CPU obbligatorio né parser per insegna; common semantic JSON, raw abbreviations/evidence, unknown/review; separate resolver/classifier | T02 actual model/capability/latency, T14 multi-layout smoke; OCR optional only on measured need |
| ADR-31 | Accepted direction | High priority: Microsoft.Extensions.AI (+ OpenAI bridge), OpenAI .NET SDK, JsonSchema.Net, SkiaSharp as implementation defaults (09); no custom equivalents without demonstrated incompatibility, no Python/extra deps without benefit | T02/T09/T12 stable versions, license/compatibility, Linux native smoke, actual endpoint and schema validation; documented fallback only if blocked |

## M0 — only technical items still open
Owner/decision/version/evidence and blocker status in decision log. Verify pinned package/toolchain matrix, Sparky authorized reachable model and image/JSON protocol, Android APK HTTPS auth mechanism, budgets/limits/retention of technical artifacts, physical ERD/FK/lock order, decimal precision/rounding, OpenAPI/JSON schemas per feature, small pilot and revised estimate. Adopt reversible defaults (ADR-05/17) unless evidence contraindicates; no separate user question. User intervention only for unavailable resources/permission, material scope/cost/security changes or incompatible stack. G0a technical closure by coordinator inside approved baseline after evidence; G0b real proof, no bypass except explicit scoped exception. No auth, sharing, UI, retention, Git or testing preference to ask again. Official docs entry points for verification: https://angular.dev/ ; https://ionicframework.com/docs/angular/overview ; https://capacitorjs.com/docs ; https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core ; https://www.postgresql.org/docs/current/pgtrgm.html ; https://github.com/ggml-org/llama.cpp ; https://learn.microsoft.com/en-us/aspnet/core/security/authentication/identity . No installed version proof implied.

ADR-30/31 extend register; Quartz, vision-first and four high-priority libraries approved as direction; actual versions, integration and compatible model not tested. No automatic substitution of dependencies or import of external catalogs.
<a id="adr-32"></a>

## ADR-32 — PWA first

Approvato dal committente il 30 novembre 2026. Da M1 a M5 usare la PWA Ionic/Angular installabile su smartphone e desktop. HTTPS same-origin, cookie Identity e CSRF, caching dei soli asset pubblici. Android nativo e prova su dispositivo sono differiti a M6 (T03, T35, G6). Conservare lo spike e riusare il contratto del trasporto nativo in quella fase. G0b richiede la prova vision reale su Sparky. Resta valida l’eccezione fake/manuale M1/M2 con stop prima di T18/G2. La decisione aggiorna la sequenza di ADR-01 e ADR-25.

<a id="adr-33"></a>

## ADR-33 — OpenRouter come provider cloud opt-in per specialista (epic OR)

Approvato dal committente con il mandato operativo dell'epic OR (2 dicembre 2026), su piano [OPENROUTER-INTEGRATION-PLAN](../execution/OPENROUTER-INTEGRATION-PLAN.md). Deroga circoscritta al vincolo «niente inferenza cloud automatica»: l'inferenza cloud resta **mai automatica**.

- `AiProviderKind` = `Fake | Sparky | OpenRouter` (valori persistiti per nome, mai rinominati). Sparky/llama.cpp e Fake invariati; `Ai:Mode=Fake|Sparky` continua a funzionare identico senza OpenRouter.
- OpenRouter disponibile solo se `Ai:OpenRouter:Enabled=true` **e** chiave `Ai:OpenRouter:ApiKey` (secret file, mai UI/log/repo). Base URL fissa `https://openrouter.ai/api/v1`, non configurabile. `Ai:Mode=OpenRouter` ammesso per installazioni solo cloud.
- Routing per `pin.Provider`, mai per impostazione globale; nessun fallback tra provider o modelli (`models`, auto-router e fallback vietati), `require_parameters=true`, `provider.data_collection=deny`, `provider.zdr=true`, `provider.sort=price`.
- L'invio cloud richiede un'assegnazione esplicita dell'amministratore AI per quello specialista. Installazione personale: l'abilitazione di deploy + assegnazione costituiscono l'opt-in del proprietario. Opt-in per workspace multiutente differito (fuori Slice 01 personale), annotato nel gate OR-G4.
- Spike SDK (OR01): il bridge Microsoft.Extensions.AI non espone `usage.cost`, ID generazione e provider upstream senza leggere il body grezzo; OpenRouter usa quindi un adapter HTTP tipizzato `System.Net.Http.Json` isolato dietro `IAiProvider` (nessuna nuova dipendenza). Sparky continua a usare OpenAI SDK + bridge.
- Contratto di metering: `AiProviderResult.Usage` (`AiUsageMetadata`) letto prima della validazione e conservato anche sui fallimenti; costo = `usage.cost` riportato (USD, `decimal`), mai ricostruito da listino; dato mancante = unknown, non zero. Ledger tecnico `processing.ai_usage_calls`, una riga per tentativo.
- Trascrittore: Vision dichiarata non implica compatibilità. Un modello OpenRouter per `ReceiptTranscriber` usa un contratto versionato distinto (OR07) e resta «da verificare» finché un probe non lo dimostra.
