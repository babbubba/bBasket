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

> **Parzialmente superato da [ADR-34](#adr-34)** (2 dicembre 2026): la base URL fissa «non configurabile», la chiave solo da secret file e il fallimento all'avvio con OpenRouter abilitato senza chiave non valgono più. URL, abilitazione e chiave di OpenRouter e Sparky/llama.cpp sono modificabili dal pannello admin AI con le protezioni di ADR-34. Restano validi routing per pin, nessun fallback, parametri di privacy, metering e trascrittore.

- `AiProviderKind` = `Fake | Sparky | OpenRouter` (valori persistiti per nome, mai rinominati). Sparky/llama.cpp e Fake invariati; `Ai:Mode=Fake|Sparky` continua a funzionare identico senza OpenRouter.
- OpenRouter disponibile solo se `Ai:OpenRouter:Enabled=true` **e** chiave `Ai:OpenRouter:ApiKey` (secret file, mai UI/log/repo). Base URL fissa `https://openrouter.ai/api/v1`, non configurabile. `Ai:Mode=OpenRouter` ammesso per installazioni solo cloud.
- Routing per `pin.Provider`, mai per impostazione globale; nessun fallback tra provider o modelli (`models`, auto-router e fallback vietati), `require_parameters=true`, `provider.data_collection=deny`, `provider.zdr=true`, `provider.sort=price`.
- L'invio cloud richiede un'assegnazione esplicita dell'amministratore AI per quello specialista. Installazione personale: l'abilitazione di deploy + assegnazione costituiscono l'opt-in del proprietario. Opt-in per workspace multiutente differito (fuori Slice 01 personale), annotato nel gate OR-G4.
- Spike SDK (OR01): il bridge Microsoft.Extensions.AI non espone `usage.cost`, ID generazione e provider upstream senza leggere il body grezzo; OpenRouter usa quindi un adapter HTTP tipizzato `System.Net.Http.Json` isolato dietro `IAiProvider` (nessuna nuova dipendenza). Sparky continua a usare OpenAI SDK + bridge.
- Contratto di metering: `AiProviderResult.Usage` (`AiUsageMetadata`) letto prima della validazione e conservato anche sui fallimenti; costo = `usage.cost` riportato (USD, `decimal`), mai ricostruito da listino; dato mancante = unknown, non zero. Ledger tecnico `processing.ai_usage_calls`, una riga per tentativo.
- Trascrittore: Vision dichiarata non implica compatibilità. Un modello OpenRouter per `ReceiptTranscriber` usa un contratto versionato distinto (OR07) e resta «da verificare» finché un probe non lo dimostra.

<a id="adr-34"></a>

## ADR-34 — URL, abilitazione e chiave dei provider modificabili dal pannello admin AI

Richiesta del committente del 2 dicembre 2026; supera in parte ADR-33 (URL fisso, chiave solo da file) e l'invariante «niente secret/URL editabili». Vincolo: solo PostgreSQL e ASP.NET Core Data Protection, nessun Vault né servizio esterno.

- **Ambito.** OpenRouter e Sparky/llama.cpp (`AiProviderKind` configurabili; Fake no). Per ciascuno, in modo indipendente: URL, abilitazione, chiave. Permesso `AiConfigurationAdmin`; account senza permesso: 403.
- **Precedenza per valore.** Riga DB (`processing.ai_provider_settings`) se presente e non azzerata; altrimenti `ai.env` e file chiave del deploy; altrimenti default (OpenRouter `https://openrouter.ai/api/v1`, spento). Ogni valore riporta la sorgente `database | deployment | default`. Azzeramento per provider (`DELETE`) = tornare al deploy; la riga resta come tombstone così la versione non si ripete.
- **Avvio senza chiave.** L'API parte anche con OpenRouter abilitato e nessuna chiave: il provider è `notConfigured` con errore esplicito (`provider_not_configured`), nessun fallback ad altro provider o modello. Una chiave malformata nel deploy resta un errore di avvio. Sparky senza `BaseUrl` nel deploy parte e resta non configurato finché il pannello non lo fornisce. Installazioni Fake-only, Sparky-only da `ai.env`, Sparky+OpenRouter e OpenRouter da deploy restano invariate; una tabella senza righe equivale al solo deploy.
- **Chiave write-only.** Accettata solo in `PUT` (`apiKeyAction=replace`) e nel body del test; salvata cifrata con Data Protection (scopo legato al provider), mai restituita, loggata, scritta in errori o nell'OpenAPI; `ToString` dei record la omette. Azioni: `keep | replace | remove | useDeployment`. llama.cpp può non avere chiave (nessun header `Authorization`). Una chiave non decifrabile è segnalata (`apiKeyUnreadable`) e mai sostituita con quella del deploy. Il key ring è persistente (volume `data-protection`, protetto dal PFX, incluso in backup/ripristino/aggiornamento); senza certificato/directory l'API non offre endpoint privati.
- **Anti-SSRF.** Solo `https` per OpenRouter (`http` ammesso per Sparky), niente credenziali nell'URL, niente query/fragment, path atteso (`/v1` per Sparky), lunghezza limitata. OpenRouter: host `openrouter.ai` più gli host elencati in `Ai__OpenRouter__AllowedHosts` (deploy, non editabile da UI); Sparky: se `Ai__Sparky__AllowedHosts` è valorizzata solo quegli host, altrimenti i vincoli esistenti. Controllo dell'indirizzo **al momento della connessione** (ConnectCallback: OpenRouter solo indirizzi pubblici, Sparky solo privati/LAN), redirect e proxy disabilitati, mai un IP privato/loopback/link-local per il cloud. Una chiave non segue l'URL verso un altro host: serve `replace` o `remove` (422 `api_key_required`); `useDeployment` solo verso la destinazione del deploy.
- **Correzioni della revisione di sicurezza (2 dicembre 2026).** `keep`/`useDeployment` rifiutano (422 `api_key_required`) ogni destinazione diversa da quella a cui la chiave era affidata, anche se la destinazione precedente è sconosciuta o la chiave salvata non è decifrabile (si guarda dove la chiave è conservata, non il valore). Sparky da pannello rispetta `Ai:Sparky:AllowPrivateHttp` e non può usare loopback (né a livello di URL né di connessione: il loopback è ammesso solo per l'host dell'endpoint del deploy); `Ai:Sparky:AllowedHosts` è raccomandata. IPv6 con IPv4 incorporato o tunnel (`::/96`, `64:ff9b::/96`, `64:ff9b:1::/48`, `2002::/16`, `2001::/32`) non è mai pubblico. La versione delle impostazioni verificata dall'harness viaggia con la richiesta e il provider la confronta con la connessione che sta per usare (`provider_settings_changed` anche se la modifica avviene tra controllo e chiamata). Se la tabella non è leggibile (errore diverso da tabella mancante) i provider configurabili sono non configurati, senza ripiego sul deploy.
- **Concorrenza e audit.** ETag `"{versione}"` e `If-Match` obbligatorio su `PUT`/`DELETE` (428 mancante, 400 malformato, 412 diverso); lock advisory e ricontrollo del permesso nella stessa transazione. Ogni modifica registra provider, utente, host, azione sulla chiave e versione, mai il valore.
- **Applicazione a caldo.** Nessun riavvio: catalogo modelli, costo/lookup, probe, client Sparky e ledger usano le impostazioni effettive; il catalogo in cache è invalidato a ogni modifica. Job accodati e in esecuzione fissati prima della modifica falliscono con `provider_settings_changed` attraverso lo stato di errore/retry esistente (versione nel pin della configurazione); un nuovo reprocess usa le nuove impostazioni.
- **Test di connessione.** Gratuito, solo `GET /key` (OpenRouter) e `GET /models` (llama.cpp), con le impostazioni salvate o con URL/chiave candidati nel body (non salvati). Risposta: esito stabile e latenza, mai corpo remoto; limite 6 richieste/minuto per utente. L'ultimo esito delle impostazioni salvate è in memoria e si azzera a ogni modifica.
- **Invariati.** Routing per pin, nessun fallback, `data_collection=deny`/`zdr`/`require_parameters`, metering, niente inferenza cloud automatica, modelli per specialista da allowlist server-side.

<a id="adr-36"></a>

## ADR-36 — Evidenza canonica dello scontrino e associazione spaziale degli importi (epic EV)

**Stato: Accepted** (3 dicembre 2026): D2, D4, D5, D7 approvate come proposte, D6 senza cifratura applicativa, D3 (v6 default) subordinata a replay autorizzato; vedi [RECEIPT-EVIDENCE-PLAN §13](../execution/RECEIPT-EVIDENCE-PLAN.md#13-decisioni). Il resto sono correzioni di difetti entro i vincoli di 04/05 e ADR-12/30. Numero 36 perché ADR-35 è riservato a OR10 punto 3.

**Contesto.** Una diagnosi offline (fake provider, 32 esecuzioni sintetiche) ha provato perdite e associazioni errate degli importi: il lettore `receipt-layout-json-v1` conserva prezzo e IVA solo nelle celle e la tokenizzazione legge solo il testo (importi irrecuperabili); i riferimenti citati non sono mai verificati nello spazio (prezzi ruotati di una riga accettati con ledger quadrato e zero anomalie); una riga di sconto letta come annotazione e una riga persa nella fusione delle tile spariscono in silenzio; il totale con etichetta e importo in box separati si perde. Il percorso nativo LFM non perde importi.

**Decisione.**
1. Un'unica rappresentazione canonica dell'evidenza per segmento: testo canonico (celle unite come nel nativo), celle, token con cella di origine, box raffinato e grezzo con qualità, provenienza (contratto, provider, tile, esito della fusione) e conflitti espliciti; persistita in modo additivo nel checkpoint jsonb.
2. Associazioni economiche (importo, quantità, prezzo unitario, IVA, sconti, pagamenti, totale) validate deterministicamente con la geometria e la sua incertezza per qualità (regola versionata `spatial-v1`): un'associazione incompatibile con la posizione fisica è rifiutata anche se il totale quadra; un'associazione non verificabile è dichiarata `Unverified`, mai promossa a verificata. Recuperi solo da evidenza verificata, sempre con warning.
3. Nessuna perdita silenziosa: righe economiche lette come annotazione, letture discordanti delle tile e testo/celle in disaccordo diventano anomalie e copertura incompleta.
4. Prezzi condivisi solo da righe con associazione verificata, modificata o attestata dal proprietario (policy `eligibility-v2`; storico invariato salvo decisione diversa).
5. Prompt `receipt-interpret-v6` con riferimenti spaziali compatti (riga visiva, cella) al posto delle bbox; default solo dopo replay autorizzato; la sicurezza non dipende dal prompt.
6. Modalità diagnostica strutturata opzionale: spenta per default da configurazione di deploy, storage privato del workspace, TTL breve, accesso admin AI limitato al proprio workspace, audit, nessun contenuto nei log.
7. Percorso nativo `receipt-layout-v1` invariato (golden byte per byte su evidenza e prompt v5).

**Conseguenze.** Due migrazioni additive (stato di associazione per riga; indice della diagnostica), OpenAPI additiva, nuovi codici di anomalia; più righe in revisione con trascrittori senza box affidabili; nessuna nuova dipendenza. Piano ed esecuzione: [RECEIPT-EVIDENCE-PLAN](../execution/RECEIPT-EVIDENCE-PLAN.md).

**Calibrazione e limiti noti (review 4 dicembre 2026).** La regola corrente è `spatial-v2` (tolleranze per qualità del box: Refined 0,10, Detected 0,15, Estimated 0,50 dell'altezza; costanti reversibili, versione registrata nel checkpoint del segmento). Nel percorso nativo un articolo su più righe con box Estimated (refiner fallito) resta `Unverified` ed esce dai prezzi condivisi fino ad attestazione; con box Refined è `Verified`. Rischio accettato: se l'interprete cita esplicitamente due righe articolo complete e l'importo stampato è solo sulla seconda, senza altri claim su quella riga, la geometria non distingue una descrizione su due righe da due articoli distinti e la riga resta `Verified`; lo stesso vale se un claim cita solo una descrizione senza prezzo e nomina quantità, prezzo unitario e importo coerenti stampati sulla riga dell'articolo successivo. Distinguerli richiederebbe euristiche sul testo, escluse da questo ADR. Il mercato resta protetto dalla quadratura (`Reconciled`), dall'identità di prodotto verificata e dalla conferma del proprietario.
