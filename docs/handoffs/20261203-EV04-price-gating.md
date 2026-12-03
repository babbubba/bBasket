# Handoff EV04 / EV (ADR-36) WP-D / subagente IMPLEMENTAZIONE gating prezzi condivisi

- Timestamp UTC: 2026-12-03
- Parent session ID / task packet path: coordinatore epic EV; packet [20261203-EV-packet.md](20261203-EV-packet.md) riga «EV04 WP-D gating mercato»; design [RECEIPT-EVIDENCE-PLAN](../execution/RECEIPT-EVIDENCE-PLAN.md) §8, §12 WP-D, §13 (D2, D4 approvate)
- Handoff file destination and transfer to coordinator (source + canonical path): `C:\source\repos\babbubba\bBasket-evD\docs\handoffs\20261203-EV04-price-gating.md` (canonico nello stesso path dopo integrazione)
- Active lock paths / claimed UTC: nessun lock residuo; file scritti elencati sotto «Modifiche»
- Autore/role: subagente (implementazione WP-D)
- Requested / actual model ID and effort: richiesto Sol high / effettivo claude-opus-5-5, effort non esposto
- Escalation / delegation count: nessuna / 0 deleghe. La sessione è stata interrotta da un riavvio prima di qualunque scrittura (worktree pulito alla ripresa); lavoro ripreso e completato
- Usage metrics: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD: `feature/ev04-price-gating`, worktree `C:\source\repos\babbubba\bBasket-evD`, start `e1eb456`, end `e1eb456` + diff non committato (nessun commit, come da istruzioni)
- Assigned task, R IDs, gate, owner: EV04 (R8, R3 lato collegamento anomalia/riga); nessun gate; owner coordinatore; review Astra su sicurezza dati condivisi prevista dal packet
- Stato proposto: REVIEW (DONE candidate dopo esecuzione dei test DB con Postgres e review)
- Handoff precedenti consultati: [20261203-EV00-contracts.md](20261203-EV00-contracts.md), [20261202-OR06b-openapi.md](20261202-OR06b-openapi.md) (procedura export OpenAPI), handoff T19/T30 (uso di dotnet-ef)
- Spec/ADR e versione consultate: AGENTS (baseline 3.4), ADR-36 (Accepted), RECEIPT-EVIDENCE-PLAN §8/§12/§13, spec 03 (PriceObservationSource: «al massimo una fonte Published per receipt+line identity»)

## Scope e risultato
Obiettivo: un dato economico dubbio non alimenta mai automaticamente le osservazioni di prezzo condivise. Non-scope (non toccati): assembler/regole spaziali (WP-B), wire mapper (WP-A), stato delle anomalie in `ReceiptAnomalyReview`, UI (WP-G), diagnostica (WP-E), TASKBOARD/LATEST.

Criteri:
- Colonna `personal.receipt_line_versions.amount_association` (`NotAssessed|Verified|Unverified|Conflict|Manual|Attested`, default `NotAssessed`, check): PASS (migrazione additiva, `has-pending-model-changes` = nessuna differenza).
- Il mapper persiste `AiReceiptLine.AmountAssociation` quando la bozza diventa righe; valore ignoto → `Unverified` (fail closed), null → `NotAssessed`; riga letta due volte (overlap) → la meno affidabile: PASS (unit test).
- Policy `eligibility-v2`: `Unverified`/`Conflict` → `PendingReview` motivo `AmountAssociationUnverified`, nessun prezzo derivato; `Verified`/`Manual`/`Attested`/`NotAssessed` → regole v1 invariate; valore enum ignoto → non fidato: PASS (unit test policy).
- Storico `NotAssessed` mantiene l'idoneità (D4), nessun ritiro retroattivo: PASS a livello policy (unit); DB test scritto, NOT RUN.
- Modifica reale dell'importo → `Manual`; ri-salvataggio con lo stesso importo (l'editor invia tutte le righe) NON sblocca: PASS (unit su `LineAmountAssociations.AfterOwnerSave`); DB test scritto, NOT RUN.
- Endpoint di attestazione (workspace-scoped, per principal, If-Match + Idempotency-Key, idempotente, audit nella revisione successiva): implementato; contratto OpenAPI PASS (test senza DB); comportamento DB NOT RUN.
- `ReceiptLineView.amountAssociation` (OpenAPI additiva) e client rigenerato: PASS (`api:check` 0, `typecheck` 0).
- Tutti i percorsi che creano osservazioni di mercato sono gated: PASS per analisi del codice (unico writer di `pricing.price_observations` è `PriceProjection.ReevaluateAsync`, che chiama sempre `PricePublicationPolicy.Decide` con `AmountAssociation` della riga; trigger: conferma, relink catalogo, backfill/grant, revoca, cambio identità catalogo, `--backfill-prices`).
- Nessun doppio sorgente al cambio di regola: PASS per costruzione (vedi sotto) + DB test scritto, NOT RUN.
- R3 (conflitto collegato alla riga): `AmountAssociationConflict` ora collegata alla riga dal mapper (unit test); il blocco della conferma ordinaria resta quello esistente (ogni anomalia rende la copertura incompleta).

## Modifiche
`git diff --stat`: 16 file modificati (+447/−15) + 4 nuovi. Nessun commit.
- `src/backend/bBasket.Domain/Pricing/PricePublicationPolicy.cs`: enum `LineAmountAssociation` (persistito per nome), `AmountAttestationOutcome`, classe pura `LineAmountAssociations` (`AfterOwnerSave`, `Attest`), `PriceSourceFacts.AmountAssociation` (default `NotAssessed`), `PolicyVersion = "eligibility-v2"` → `RuleVersion = "price-norm-v1+eligibility-v2"`, costante `AmountAssociationUnverified`, `AmountTrusted(...)`; controllo in `Decide` dopo stato ricevuta e identità, prima della derivazione/autorizzazione.
- `src/backend/bBasket.Infrastructure/Persistence/ReceiptRecords.cs`: `ReceiptLineVersion.AmountAssociation`.
- `src/backend/bBasket.Infrastructure/Persistence/ReceiptModel.cs`: conversione stringa (24), `HasDefaultValue(NotAssessed)`, check `ck_line_versions_amount_association`.
- Migrazione `src/backend/bBasket.Infrastructure/Persistence/Migrations/20261203215749_EvAmountAssociation.cs` (+ `.Designer.cs`): `AddColumn amount_association varchar(24) NOT NULL DEFAULT 'NotAssessed'` + `AddCheckConstraint`; Down simmetrico. Additiva: le righe esistenti diventano `NotAssessed` (D4).
- Diff dello snapshot `BasketDbContextModelSnapshot.cs` (+10 righe): proprietà `AmountAssociation` (`IsRequired`, `ValueGeneratedOnAdd`, `HasMaxLength(24)`, `HasDefaultValue("NotAssessed")`, colonna `amount_association`) e `t.HasCheckConstraint("ck_line_versions_amount_association", ...)` nell'entità `ReceiptLineVersion`. File migrazione/snapshot normalizzati a LF con BOM come gli esistenti (dotnet-ef li aveva scritti CRLF).
- `src/backend/bBasket.Infrastructure/Extraction/ReceiptExtractionMapper.cs`: valorizza `AmountAssociation` della riga (`AssociationOf`), `Stricter` sulle righe lette due volte, `LinkedLine` (collega `UnreadAmount` come prima, regola esatta; `AmountAssociationConflict` per insieme esatto di frammenti o, in mancanza, unica riga i cui frammenti sono tutti citati; ambiguità → nessun collegamento).
- `src/backend/bBasket.Api/Receipts/ReceiptDraftLines.cs`: salvataggio bozza usa `LineAmountAssociations.AfterOwnerSave` (riga nuova con importo → `Manual`; importo mostrato cambiato → `Manual`; altrimenti invariato); `View` espone `AmountAssociation`.
- `src/backend/bBasket.Api/Receipts/ReceiptSnapshot.cs`: `CopyTo` copia `AmountAssociation` (bozza → revisione, revisione → bozza di revisione, relink catalogo).
- `src/backend/bBasket.Api/Receipts/ReceiptContracts.cs`: `ReceiptLineView.AmountAssociation = "NotAssessed"` (ultimo parametro, additivo), nuovo `ReceiptAmountAttestationResponse(ReceiptId, DraftId, DraftVersion, LineIdentityId, AmountAssociation, Changed)`.
- Nuovo `src/backend/bBasket.Api/Receipts/ReceiptAmountAttestation.cs` + 2 righe in `ReceiptEndpoints.cs` (registrazione scoped e map).
- `src/backend/bBasket.Api/Market/PriceProjection.cs`: `AmountAssociation = line.AmountAssociation` nei fatti; `BackfillAsync` con `NOT EXISTS` su (workspace, revisione, identità di riga) per qualsiasi `rule_version`.
- `src/frontend/openapi/api-v1.json` (+169, solo il nuovo path, il nuovo schema e la proprietà `amountAssociation` di `ReceiptLineView`) e client rigenerato `src/frontend/src/app/api/generated/{index,sdk.gen,types.gen}.ts` (nuova funzione `attestReceiptLineAmount`, tipi relativi). Frontend toccato solo per il client generato.
- Test: `tests/bBasket.Api.Tests/PricePublicationPolicyTests.cs` (asserzione versione → v2, +5 test gating), `tests/bBasket.Api.Tests/MarketPriceTests.cs` (solo la stringa della regola attesa → v2), nuovo `tests/bBasket.Api.Tests/PriceGatingTests.cs` (3 classi: regole pure, contratto OpenAPI, test DB).

### Endpoint di attestazione (interfaccia per WP-G)
`POST /api/v1/receipts/{receiptId}/drafts/{draftId}/lines/{lineIdentityId}/amount-attestation`, operationId `AttestReceiptLineAmount`, header obbligatori `If-Match: "<draftVersion>"` e `Idempotency-Key`, nessun body. Risposta 200 `ReceiptAmountAttestationResponse` + `ETag` (nuova versione bozza) + `Location` della bozza.
- `Unverified`/`Conflict` con importo mostrato → `Attested`, versione bozza +1, `changed: true`.
- `Attested`/`Manual` → no-op idempotente, versione invariata, `changed: false`.
- `Verified`/`NotAssessed` → 409 `amount_attestation_not_required`; `Conflict`/`Unverified` senza importo → 422 `amount_required` (il proprietario deve inserire l'importo: diventa `Manual`).
- 404 `not_found` per ricevuta/bozza di altro workspace o riga sconosciuta; 412 versione obsoleta; 428 senza If-Match; 409 bozza non modificabile; 403 attore non attivo; replay con stessa chiave = stesso risultato, payload diverso = 409 `idempotency_conflict`.
- Audit: come da piano §8 «audit nella revisione successiva»: la riga pubblicata conserva `Attested` (visibile anche in `GET .../revisions/{id}`), insieme a publisher e ora della revisione; nessuna nuova tabella. L'operazione è inoltre registrata 7 giorni nella tabella idempotenza (esistente). Un audit dedicato per singola attestazione richiederebbe di toccare `ReceiptPublicationModel.cs` (fuori ownership): vedi domande aperte.

### Prova «nessun doppio sorgente al cambio di regola»
- Indici esistenti: `ux_price_sources_snapshot_rule (workspace, revision, line_identity, rule_version)` e `ux_price_sources_published_line (workspace, receipt, line_identity) WHERE status='Published'`.
- Senza correzione, il cambio `eligibility-v1 → v2` faceva inserire a `BackfillAsync` (grant, `--backfill-prices`) un secondo sorgente v2 per ogni riga storica con sorgente v1 (l'indice per regola non lo impedisce); la rivalutazione li avrebbe pubblicati entrambi e l'indice parziale avrebbe fatto fallire con eccezione l'intera decisione di autorizzazione.
- Correzione: `BackfillAsync` crea un sorgente solo se non esiste già alcun sorgente per (workspace, revisione, identità) con qualsiasi regola; il sorgente v1 esistente viene rivalutato con la policy corrente (D4: `NotAssessed` = idoneità v1) e conserva il suo `rule_version`. `RevisionPublishedAsync` crea sorgenti solo per revisioni nuove (id nuovo), quindi non può duplicare. Backfill concorrenti sono serializzati dal lock esclusivo di workspace esistente.
- DB test `History_keeps_its_eligibility_and_the_rule_change_never_creates_a_second_source_for_a_line` (sorgente forzato a `eligibility-v1`, doppio grant, revoca/riattivazione) + invariante SQL «nessuna (workspace, revisione, identità) con due sorgenti» e «nessun sorgente Published su riga Unverified/Conflict»: scritti, NOT RUN.

## Test ed evidenze
| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| `dotnet <sdk 10.0.403>\dotnet.dll build src\backend\bBasket.Api\bBasket.Api.csproj -p:NoWarn=NU1507 -p:WarningsNotAsErrors=NU1507` | SDK 10.0.403, Windows | 0 | PASS | 0 avvisi, 0 errori |
| `dotnet <sdk>\dotnet.dll tool restore` (manifest repo) | dotnet-ef 10.0.15 | 0 | PASS | nessun file modificato |
| `dotnet exec <nuget>\dotnet-ef\10.0.15\...\dotnet-ef.dll migrations add EvAmountAssociation --project ...Infrastructure --startup-project ...Api --output-dir Persistence/Migrations --no-build` (lanciato dallo scratchpad per evitare global.json 10.0.404) | dotnet-ef 10.0.15, nessun DB | 0 | PASS | `20261203215749_EvAmountAssociation` |
| stesso tool `migrations has-pending-model-changes --no-build` | dotnet-ef 10.0.15 | 0 | PASS | «No changes have been made to the model since the last migration.» |
| `dotnet test tests\bBasket.Api.Tests --filter "...TempOpenApiExport\|~PriceGating\|~PricePublicationPolicy\|~ApiSmokeTests"` (export OpenAPI con test temporaneo poi rimosso) | SDK 10.0.403 | 0 | PASS | 52 superati, 3 ignorati (DB) |
| `node scratchpad\merge-openapi.mjs` (applica al documento committato solo path/schema/proprietà nuovi; verificato round-trip identico prima) | node | 0 | PASS | diff residuo export↔file = solo rumore preesistente (servers.url, ordine 200/201 in 2 risposte, `JsonElement: { }`) |
| `npm ci --ignore-scripts` (src/frontend, da lockfile) | npm | 0 | PASS | 381 pacchetti; node_modules ignorato da git |
| `npm run api:check` prima / `npm run api:generate` / `npm run api:check` dopo | @hey-api/openapi-ts del lockfile | 1 / 0 / 0 | PASS | client stale prima, allineato dopo |
| `npm run typecheck` | ngc | 0 | PASS | |
| `dotnet test tests\bBasket.Api.Tests --filter "NativeLayoutGolden\|ReceiptEvidence\|ReceiptReferenceAssembler\|ReceiptLayout\|ReceiptTranscription\|ReceiptSemantics\|AiHarness\|PriceGating\|PricePublicationPolicy\|PriceNormalization\|ApiSmokeTests\|ReceiptLedger\|MarketPrice\|ReceiptPublication\|ReceiptExtraction"` (FullyQualifiedName~ ciascuno) | SDK 10.0.403 | 0 | PASS | 239 superati, 32 ignorati (PostgresFact senza DB); golden nativo verde senza rigenerazione |
| `dotnet <sdk>\dotnet.dll build src\backend\bBasket.sln` | SDK 10.0.403 | 0 | PASS | 0 avvisi, 0 errori |

Test nuovi senza DB (eseguiti, PASS): `PriceGatingRuleTests` (7 test/teorie: re-save non sblocca, importo cambiato/nuovo → Manual, transizioni attestazione, mapping assembler→colonna incluso fail-closed, `Stricter`, `LinkedLine`), `PriceGatingContractTests` (OpenAPI), 5 nuovi test in `PricePublicationPolicyTests` (Verified/Manual/Attested idonei; Unverified/Conflict PendingReview senza prezzo anche senza opt-in; NotAssessed identico a v1; ordine dei motivi; valore ignoto non fidato).

Test DB scritti e compilati, **NOT RUN: Docker down** (nessun Postgres effimero):
- `PriceGatingTests.Unverified_line_stays_private_after_a_resave_and_is_published_only_after_the_owner_attests_it` (re-save, conferma → PendingReview senza osservazione, grant ripetuto, revisione, 404 altro workspace, 412/428/404 riga, attestazione + replay + no-op, conferma → un solo Published, invarianti).
- `PriceGatingTests.Conflict_line_is_published_after_the_owner_edits_its_amount_and_a_verified_line_needs_no_attestation` (Conflict + modifica importo → Manual → Published; Verified → 409; Conflict senza importo → 422).
- `PriceGatingTests.History_keeps_its_eligibility_and_the_rule_change_never_creates_a_second_source_for_a_line`.
- Esistenti DB toccati: `MarketPriceTests` (attende `price-norm-v1+eligibility-v2`), `ReceiptPublicationTests`, `ReceiptExtractionTests`: NOT RUN (Docker down). Comando per il coordinatore: `dotnet test tests\bBasket.Api.Tests --filter "FullyQualifiedName~PriceGating|FullyQualifiedName~MarketPrice|FullyQualifiedName~ReceiptPublication|FullyQualifiedName~ReceiptExtraction|FullyQualifiedName~ReceiptReviewCatalog"` con `BBASKET_TEST_POSTGRES` impostato.
Nessuna chiamata AI live/cloud; dati solo sintetici («Articolo EV04 …», «Synthetic shop»).

## Blocchi/rischi
- **Dipendenza critica dal wire mapper / assembler:** EV00 ha lasciato non assegnata la copia di `AiReceiptWireLine.AmountAssociation` → `AiReceiptLine.AmountAssociation` in `ReceiptExtractionWireMapper` (WP-A) e la valorizzazione per ogni riga è di WP-B. Se dopo l'integrazione A/B il campo non arriva al mapper, tutte le righe nuove risultano `NotAssessed` e il gating non scatta mai (fail-open per costruzione D4). Il coordinatore deve verificarlo dopo l'integrazione (es. scenario H1/«prezzi ruotati» della matrice WP-F: righe `Conflict` → sorgente `PendingReview`). Alternativa fail-closed (null da estrazione nuova → `Unverified`) non adottata perché romperebbe i checkpoint pre-EV ripresi e contraddice «null = non valutato» del contratto EV00: decisione eventuale del coordinatore.
- **UX copertura:** come ogni modifica, l'attestazione incrementa la versione della bozza; la copertura completa dell'estrazione vale solo alla `AppliedDraftVersion`, quindi dopo un'attestazione la conferma ordinaria richiede la `coverageAttestation` (stesso comportamento di qualunque modifica esistente). Non cambiato.
- **Stato anomalie:** `ReceiptAnomalyReview` (fuori ownership) risolve solo `UnreadAmount`; `AmountAssociationConflict` collegata alla riga resta `Open` anche dopo modifica/attestazione (solo stato UI; il blocco reale è la copertura). Da valutare con WP-G / chi possiede `ReceiptAnomalyReview.cs`.
- Valore `Attested` distinto da `Manual` (il piano diceva «equivale a Manual»): scelta tecnica reversibile per distinguere nell'audit importo inserito vs importo stampato confermato; per la policy sono equivalenti.
- Migrazioni: X4 aggiunge `X4Retailers` e `X4PrintedMerchantKey` su altro branch; chi integra per secondo rigenera lo snapshot (il diff di EV04 è limitato alle 10 righe sopra). WP-E (`EvExtractionDiagnostics`) va generata dopo D come da piano.
- Workaround ambiente (nessun file di configurazione modificato): SDK 10.0.404 assente → build/test via `dotnet.dll` 10.0.403, dotnet-ef eseguito dallo scratchpad; NU1507 neutralizzato da riga di comando. `npm ci --ignore-scripts` ha creato `src/frontend/node_modules` (ignorato da git) nel worktree.
- Ownership: toccati solo i path del packet; `ReceiptContracts.cs` (contiene `ReceiptLineView`) e `ReceiptEndpoints.cs` (2 righe di registrazione) come punti di aggancio dell'endpoint; `MarketPriceTests.cs` solo stringa della versione regola.

## Ripresa
Prossimo passo: il coordinatore verifica il diff, esegue i test DB elencati con Postgres effimero, chiede la review Astra (sicurezza dati condivisi), committa su `feature/ev04-price-gating` e integra nell'ordine A → C → B → D; dopo il rebase su A/B/C rigenerare la migrazione se lo snapshot è cambiato, ri-esportare OpenAPI/rigenerare il client se altri WP hanno toccato l'API, verificare che `AmountAssociation` arrivi dal wire mapper. Non rifare: policy v2, guardia del backfill, endpoint, client. Domande aperte: (1) audit dedicato per attestazione (nuova azione in `ReceiptLifecycleAudit` richiede `ReceiptPublicationModel.cs` + versione ricevuta) sì/no; (2) fail-closed per null dall'estrazione sì/no. Checklist: diff reviewed, tests recorded, secrets excluded, handoff persisted, coordinator notified via report finale. Board/LATEST non modificati.
