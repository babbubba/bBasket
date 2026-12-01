# Handoff T25-backend / T25 / subagent backend-AI

- Timestamp UTC: 2026-12-01
- Parent session ID / task packet path: coordinatore M3; packet nel prompt del coordinatore (task T25, docs/execution/tasks/M3.md#t25)
- Handoff file destination and transfer to coordinator (source + canonical path): `docs/handoffs/20261201-T25-orchestration.md` committato su `feature/t25-orchestration` nel worktree `C:\source\repos\babbubba\bBasket-t25`
- Active lock paths / claimed UTC: nessuno; worktree rilasciato
- Autore/role (coordinator/subagent): subagente backend/AI
- Requested / actual model ID and effort (Unknown if not exposed), profile, routing reason: sonnet / high richiesti; actual Unknown; backend/AI
- Escalation (prior attempts, cause, next model) / delegation count: nessuna / 0
- Usage metrics if exposed: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD: `feature/t25-orchestration`, start `77b2026` (dev), codice `37eb883`, handoff nel commit successivo
- Assigned task, R IDs, gate, owner: T25 Orchestrazione specialisti; R-04, R-06, R-07, R-11; nessun gate; owner Backend/AI
- Stato proposto: REVIEW (solo fake provider, nessuna chiamata live)
- Handoff precedenti consultati: X1 anomalie, T19 retailers, T21 alias, T22 resolver, T23 classifier
- Spec/ADR e versione consultate: AGENTS.md (baseline 3.4), M3.md T25, 05-ai-harness.md ("Routing obbligatorio"), 03-domain.md ("Risoluzione" 1-5)

## Scope e risultato
Routing completo M3 nello stesso job Quartz, dopo estrazione/reconcile: store, alias esatti, ProductResolver, MerchandiseClassifier, budget, errori, risultati tardivi. Non-scope: UI (T26.2), proposte private di catalogo (T24), nessuna migrazione, nessun live.

| Criterio | Esito |
|---|---|
| Alias verificato + prodotto classificato: ProductId/FormatId con `VerifiedAlias`, zero chiamate resolver e classifier | PASS (`Known_verified_alias_with_a_classified_product...`, contatori 0/0, CallsUsed=2) |
| Alias noto, prodotto non classificato: solo classifier (1 chiamata), nessun resolver | PASS (`Known_alias_with_an_unclassified_product...`) |
| Riga ignota: resolver una volta (batch deduplicato), suggerimento in review, prodotto NON impostato | PASS (batch [2] per 3 righe con 2 testi, classifier [1] per la proposta) |
| Formato 400 g senza peso stampato -> 400 g `VerifiedAlias`; 380G stampato -> formato null + review, prodotto mantenuto, nessun nuovo SKU | PASS |
| Alias ambiguo: nessun match, candidati in review, nessuna chiamata specialisti | PASS |
| Errore provider (risultato Failure ed eccezione): riga irrisolta + review, job `Succeeded` | PASS (`Failed:Timeout`, `Failed:ProviderFailure`, bozza NeedsReview) |
| Budget: riserva inclusa nel budget fisso; budget esaurito -> esito parziale con motivi; batch parzialmente pagabile | PASS (budget 8 = 2+2+4; 0 chiamate residue -> `BudgetExhausted`; 20 su 21 righe inviate) |
| Crash/retry dopo checkpoint estrazione senza richiamare l'estrazione; bozza cambiata -> risultato tardivo rifiutato | PASS (stage-level: 0 estrazioni, resolver chiamato 1 volta in due esecuzioni; dopo bump versione `CompleteAsync` false, job Cancelled/TargetChanged, nessuno store/prodotto applicato) |
| Store: codice verificato nella catena -> store; solo P.IVA -> nessuno store; catena ignota -> nessuno; indirizzo unico -> store; indirizzo condiviso -> candidati | PASS |
| Edit invalida suggerimenti/identità della riga modificata | PASS (review `stale`, ProductId azzerato; riga non modificata intatta) |
| Suite completa | PASS 225/225 |

## Design del routing
1. **Pipeline** (`Resolution/ReceiptResolutionStage.cs`, `ReceiptPipelineStage`): lo stage del job diventa composito. Prima il `ReceiptExtractorStage` esistente; se riesce, `ProcessingJobStore.ApplyExtractionAsync` applica l'estrazione (mapper invariato) con job ancora Running; poi `ReceiptResolutionStage`. Il commit finale (`CompleteAsync`) applica la risoluzione e chiude il job nello stesso lock. Esiti di estrazione non riusciti seguono il percorso preesistente (nessuna risoluzione).
2. **Store** (`StoreResolver`, Infrastructure, equivalente minimo del lookup T19 senza dipendere dal progetto Api): catena da alias esatto o nome canonico normalizzato dello stampato (`MerchantName`); store solo con codice verificato nella catena (codice stampato letto dall'estrazione, `MerchantStoreCode` nella review, validato come gli altri campi di intestazione) o indirizzo normalizzato esatto unico nella catena; codice e indirizzo su store diversi -> candidati (`StoreConflict`); P.IVA mai usata. Lo store viene assegnato solo se `draft.StoreId` è null (uno store già scelto è `Preserved`) e `FiscalFingerprint` viene ricalcolato.
3. **Righe**: per Product/Return/Unknown, `AliasResolver.ResolveAsync` con chain, store, data scontrino (senza data -> tutte irrisolte con `MissingPurchaseDate`, mai una data inventata), testo di risoluzione (`ReceiptLineText.Resolution`: primo frammento stampato senza gli importi della riga) e codice stampato. Match (Gtin/RetailerCode/PrivateOverride/VerifiedAlias) -> `ProductId/FormatId` con `ResolutionSource=VerifiedAlias` (+ `FormatNetQuantity/Unit` dal formato); Ambiguous/Conflict -> `needsReview`, candidati in review, nessun prodotto. Prodotto noto con formato null -> prodotto mantenuto, `FormatUnresolved`/motivo T21, review.
4. **ProductResolver**: solo righe con `NeedsResolver && !NeedsReview`, deduplicate per testo normalizzato (le righe restano distinte, l'esito è replicato), un solo batch (chunk da 20 del resolver). `Candidate` -> suggerimento `AiProposal`, `NewProposal` -> bozza di proposta, mai applicati.
5. **MerchandiseClassifier**: solo prodotti noti non classificati (match alias con `NeedsClassifier`) e bozze `NewProposal`; i classificati noti non raggiungono mai il classifier (nessuna invocazione dello specialista se la lista è vuota). Esito = suggerimento (`Existing`/`Propose`).
6. **Budget**: `ReceiptExtractionBudget.ResolutionCalls` (default 4, 0..16, `Extraction:Budget:ResolutionCalls`). Budget job = `min(MaxCallsPerJob, segmenti x CallsPerSegment + RepairReserve + ResolutionCalls)` fissato una volta (invariato `FixCallBudgetAsync`); segmenti avviabili = `min(pianificati, (budget persistito - ResolutionCalls) / CallsPerSegment)`, pianificati = tutti se `seg x cps + repair + resolution <= Max`, altrimenti `(Max - repair - resolution) / cps`. L'estrazione non spende la riserva (`remaining = budget - ResolutionCalls - CallsUsed`). Prima di ogni specialista lo stage legge `CallBudget - CallsUsed` e invia solo le richieste pagabili (una chiamata ogni 20); le altre ricevono `BudgetExhausted` + motivo (così `ReserveCallAsync` non arriva mai a fallire il job per budget). Scadenza job superata -> stato `Timeout` + motivo. Esito complessivo `Partial` se ci sono motivi (budget, timeout, `ResolverFailed`, `ClassifierFailed`, `ResolutionUnavailable`, `MissingPurchaseDate`), warning `ResolutionPartial` in review. Mai fallimento del job per questi motivi.
7. **Checkpoint e fence**: (a) il record `ReceiptDraftExtraction` del job è il checkpoint dell'estrazione (su retry/recovery il composito lo vede e salta l'estrazione: zero chiamate estrattore); (b) dopo il resolver `SaveResolutionCheckpointAsync` scrive `Resolution` `Status=InProgress` nel `ReviewJson` legato a `InputDraftVersion = draft.Version` (stesso lock job/bozza); una ripresa con la stessa versione riusa gli esiti del resolver e non lo richiama; (c) `CompleteAsync` applica la risoluzione finale solo se `ValidateExecution` (generazione, versione bozza, stato) passa e `InputDraftVersion == draft.Version`; altrimenti il job è annullato (`TargetChanged`) e nulla viene applicato. Un job che termina dopo l'applicazione dell'estrazione lascia la bozza `NeedsReview`, mai `Failed` (`ProcessingJob.ExtractionApplied`, non persistito).
8. **Edit utente**: `ReceiptDraftLines.ReplaceAsync` scarta ProductId/FormatId/ResolutionSource (non Manual) se la descrizione cambia; l'endpoint `GET .../extraction` marca `stale` le righe il cui hash del testo (`ReceiptLineText.Hash`) non coincide e ne rimuove suggerimenti e identità.

## Review DTO (owner)
`GET /api/v1/receipts/{receiptId}/drafts/{draftId}/extraction` -> `review.resolution` (`ReceiptResolutionReview`): `status`, `inputDraftVersion`, `store {kind, chainId, storeId, candidates[], reasons}`, `lines[] {lineIdentityId, textHash, kind, provenance, productId, formatId, formatSource, needsReview, reasons[], candidates[], suggestion, proposal, merchandise, resolverState, classifierState, stale}`, `calls`, `reasons`. Nuovo anche `review.merchantStoreCode`. OpenAPI/client rigenerati (`api-v1.json` da host Development, `servers.url` invariata). `receipt-detail` non toccato: campi tutti opzionali, `typecheck` verde.

## Evidenza conteggi invocazioni
Per job: `resolution.calls` nel review (`matchedLines`, `knownClassifiedSkipped`, `resolverLines/Calls`, `classifierItems/Calls`, `budget`, `used`; chiamate = delta di `CallsUsed` per specialista, nessun testo privato) e log `Receipt resolution ...` con soli conteggi. Esempio test: alias+classificato -> 0/0/skipped 1; alias non classificato -> classifier 1; due testi ignoti + una proposta -> resolver 1 (2 righe), classifier 1 (1 elemento), CallsUsed 4.

## Modifiche
- Nuovi: `Infrastructure/Resolution/ReceiptResolutionStage.cs` (pipeline + stage), `ReceiptResolutionTypes.cs` (DTO review, testo riga/hash), `ReceiptResolutionApplier.cs`, `StoreResolver.cs`; `tests/.../ReceiptResolutionTests.cs` (12 test).
- `ProcessingJobStore`: `ApplyExtractionAsync`, `SaveResolutionCheckpointAsync`, `CompleteAsync` applica la risoluzione, `Finish` non fallisce bozze con estrazione applicata. `ProcessingResult.Resolution`, `ProcessingJob.ExtractionApplied` (NotMapped).
- `ReceiptExtractionBudget` (+`ResolutionCalls`), `ReceiptExtractorStage` (riserva, registrazione composito, `AliasResolver` registrato anche da `AddReceiptExtraction`), `ReceiptExtractionMapper` (codice negozio), `ReceiptReviewDetails` (+`MerchantStoreCode`, `Resolution`).
- Api: `ReceiptExtractionEndpoints` (stale), `ReceiptDraftLines` (invalidazione edit).
- Test esistenti aggiornati: budget (formula con riserva), `ReceiptExtractionTests` (budget 18/24, 9 segmenti elaborati nel caso oltre il cap), registrazione runner fake in `IdentityDatabase`.
- Migrazione EF: NO (`has-pending-model-changes`: nessuna modifica). Nessun file di T24 toccato (`Api/Catalog/**`, Persistence catalogo).

## Test ed evidenze
| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| `run-tests.ps1 -Filter ReceiptResolutionTests` | SDK 10.0.403, PostgreSQL 18.7 locale, fake runner | 0 | 12/12 | console |
| `run-tests.ps1 -Filter ReceiptExtraction\|ReceiptPublicationTests` (dopo la pipeline, prima dei nuovi test) | idem | 0 | 29/29 | console |
| `run-tests.ps1 -SkipRestore` (suite completa) | idem | 0 | 225/225 (212 baseline + 12 nuovi + 1 caso budget) | console |
| `ef.ps1 migrations has-pending-model-changes` | dotnet-ef 10.0.15 | 0 | nessuna modifica | console |
| `npm ci`, `npm run api:generate`, `api:check`, `typecheck` (src/frontend) | node locale | 0/0/0/0 | PASS | client coerente |
Non eseguiti: modelli live e benchmark (vietati), lint e `ng build` frontend (nessun codice UI toccato), CI remota.

## Blocchi/rischi
- Il testo di risoluzione è il primo frammento stampato della riga senza importi uguali a importo/prezzo stampati (e lettera IVA/percentuale subito dopo): se il modello mette la descrizione in un altro frammento o un nome contiene un numero uguale al prezzo, l'alias non combacia (resta candidato, mai un match errato). Da verificare nello smoke live.
- Chain: alias esatto, poi nome canonico normalizzato con restringimento `ILIKE` sulla prima parola (nessuna colonna normalizzata); nomi canonici con accenti richiedono un alias. `StoreResolver.Key` duplica `RetailerText.Key` (Api/Catalog, non modificabile qui): tenere allineate (test di equivalenza minima presente).
- Il checkpoint resolver non rilancia un resolver fallito (errore -> review); una chiamata classifier interrotta prima del commit non è checkpointata (al massimo una chiamata ripetuta, nei limiti del budget).
- Riserva risoluzione in 24 chiamate di cap: scontrini molto lunghi processano 9 segmenti invece di 11 (cap configurabile; `ResolutionCalls` 0..16).
- Con l'estrazione applicata in un commit separato, un job interrotto da cancellazione lascia comunque frammenti/righe sulla bozza (la bozza può essere già sostituita/annullata dal fence che ha causato la cancellazione).
- `ReceiptLineView` non espone ProductId/FormatId/ResolutionSource: T26.2 usa `review.resolution`; aggiungere i campi alla riga se la UI li vuole.

## Ripresa
Per T24: trasformare `lines[].proposal` (`ReceiptProductProposal`: nome, hint marca/formato, provenienza `AiProposal`) e `merchandise` (`Propose`) in una proposta privata di catalogo del workspace, riusando `textHash`/`lineIdentityId` come chiave di dedup; per T26.2: leggere `review.resolution` (store candidati, suggerimenti, `stale`). Da NON rifare: schema AI v2, migrazione, wiring nel job (fatto). Checklist: diff reviewed, tests recorded, secrets excluded, handoff persisted, coordinator notified tramite report finale. TASKBOARD e LATEST non modificati.
