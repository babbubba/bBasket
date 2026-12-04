# EVR2 — correzioni di review: harness, diagnostica, attestazione

Branch `fix/ev-review-ops` (da 9db7e55), worktree `bBasket-evR2`. Nessun commit. Subagente EVR2 (Sonnet 5.5).

## Comandi ed exit code
- Build: `dotnet <SDK 10.0.403>\dotnet.dll build tests/bBasket.Api.Tests -p:NoWarn=NU1507 -p:WarningsNotAsErrors=NU1507` → exit 0.
- Suite completa con Postgres 18.7 dedicato (`BBASKET_TEST_POSTGRES` solo nel processo di test, db `basket_test_r2`): **exit 0, 840 superati, 1 ignorato, 0 falliti** (841 totali).
- `PriceGatingTests|MarketPriceTests` insieme: exit 0, 13/13.
- Prima del fix dei test: 3 fallimenti, tutti miei (vedi sotto), risolti.

## Fallimenti segnalati dal coordinatore (root cause)
1. `PriceGatingTests.Unverified_line_stays_private...` 412 `base_revision_mismatch`: **bug del test**. Il confirm di una bozza di revisione richiede `basePublishedRevisionId` (`ReceiptPublicationWorkflow.cs:45-48`); il test mandava `{}`. L'attestazione non tocca la revisione (solo `draft.Version++`). Corretto `ConfirmAsync` (parametro opzionale, passa la revisione base).
2. `Expired_artifacts_answer_404...` 200 invece di 404: **bug del test**, non dell'endpoint. Il filtro di lettura è corretto (`ExpiresAt > clock.GetUtcNow()`, stesso `TimeProvider`); il seed usava `expiresIn = +5 min` (non scaduto) con `createdAgo = 80h`. Ora `-5 min`. Inoltre `SweepAsync` ora purga anche la diagnostica, quindi il test asserisce `sweep.PurgedDiagnostics >= 1` e un secondo purge a 0.
3. `MarketPriceTests.Publishing_racing_a_revocation...` solo insieme a PriceGating: **inquinamento di test, non bug di produzione**. Le fixture `AccountA` sono condivise; PriceGating lasciava fonti vive (non `Withdrawn`, per esempio `PendingAuthorization`). Il test di Market revoca con SQL grezzo (senza passare dalla proiezione) e il precedente `DecideAsync(true)` ripubblicava quelle fonti sotto la nuova autorizzazione: poi risultavano `Published` con `authorization_id` non più corrente (6 righe). Nelle API reali la revoca rivaluta sempre tutte le fonti vive del workspace. Fix nel test: `WithdrawLeftoversAsync` nel `finally` di PriceGating (più controllo `AssertNoStaleAuthorizationAsync` dopo la revoca, che passa: la revoca via API ritira correttamente). `PriceProjection.cs` non modificato.

## File modificati
Codice: `Infrastructure/Ai/AiHarness.cs`, `Infrastructure/Extraction/ReceiptExtractorStage.cs`, `Infrastructure/Extraction/ReceiptAnomalyReview.cs`, `Infrastructure/Diagnostics/ExtractionDiagnosticsRegistration.cs` (purger), `Infrastructure/Storage/StorageMaintenance.cs`, `Infrastructure/Storage/ObjectStorage.cs`, `Api/Receipts/ReceiptAmountAttestation.cs`, `Domain/Pricing/PricePublicationPolicy.cs`.
Test: nuovo `tests/bBasket.Api.Tests/EvOpsReviewTests.cs`; modificati `PriceGatingTests.cs`, `ExtractionDiagnosticsTests.cs`.
Doc: `docs/runbooks/operations.md`, questo handoff. Nessuna migrazione, nessun cambio di `api-v1.json`.

## Finding per finding
- **Architettura M3 (limite prompt): FIXED.** `AiHarness.MaxPromptBytes` (32 KiB) è l'unica costante pubblica, usata dall'harness. `HarnessReceiptExtractor.InterpreterPrompt(evidence, contract)` usa `Prompt(evidence, contract.Version)` e conta i byte UTF-8 del prompt finale; oltre il limite lo stage ritorna `ContextLimit` prima del dispatch. Test v5 e v6 con evidenza sintetica oversize. `ReceiptReferenceAssembler.MaxPromptBytes` (file EVR1) NON rimossa: il coordinatore la ritargetterà su `AiHarness.MaxPromptBytes` (usata solo da un test `ReceiptSpatialAssociationTests`). Nota: lo stage usa ancora `AiContracts.Receipt` (v5, default per D3); v6 è coperto dalla funzione in base alla versione del contratto passato.
- **Sicurezza 1 (TTL): FIXED.** `FileNotFound`/`DirectoryNotFound` = cancellato (purger e `FileSystemObjectStorage.Delete` tollera `DirectoryNotFound`); le righe non cancellabili sono saltate nella run (lista `skipped`) e ritentate alla successiva, senza bloccare la coda (fino a 20 batch da 200). Il purge è invocato anche da `StorageMaintenance.SweepAsync` (quindi da `--sweep-storage`), indipendente da `Processing:Enabled` (`SweepResult.PurgedDiagnostics`). Il job Quartz resta registrato solo con `Processing:Enabled=true`. Test DB: `The_purge_counts_a_missing_object...`, `The_storage_sweep_also_purges_expired_diagnostics...`.
- **Sicurezza 2 (audit attestazione): PARTIAL.** Attore, scontrino, bozza, riga e ora sono registrati nel log applicativo con event id stabile 3601 `ReceiptAmountAttested` (solo id, nessun contenuto). Una riga persistita dedicata richiede una modifica di schema: `receipt_lifecycle_audit` ha un check sulle azioni e un indice univoco `(workspace, receipt, receipt_version)` che l'attestazione (non bumpa la versione dello scontrino) violerebbe, quindi servirebbe una tabella nuova + migrazione (fuori dalla mia ownership, e X4 aggiunge migrazioni). Decisione richiesta al coordinatore.
- **Sicurezza 3 (flush nel finally): FIXED.** `FlushQuietlyAsync`: token proprio con timeout 10 s (non il token del job), cattura e ignora tutto, compresa `OperationCanceledException`. Test con sink che lancia cancellazione.
- **Sicurezza 4 (test DB eseguiti): FIXED.** Suite DB eseguita: `ExtractionDiagnosticsDatabaseTests`, `PriceGatingTests`, `AuthorizationMatrixTests`, `MarketPriceTests`, `ReceiptPublication*` tutti verdi nella run completa.
- **Economia m3: FIXED.** `ReceiptAnomalyReview`: un'anomalia `AmountAssociationConflict` collegata a una riga diventa `ResolvedManual` quando la riga è `Manual` o `Attested`, altrimenti `Open`; riga mancante → `NeedsVerification`; senza link resta `Open`. Il warning di segmento `AmountAssociationUnverified` esce da `ActiveWarnings` quando nessuna riga è più Unverified/Conflict. (`AmountAssociationUnverified` non esiste come codice anomalia, è un warning.) Test unitario.
- **Economia m4: FIXED.** `LineAmountAssociations.OwnerEnteredAmount()`/`OwnerAttestedAmount()`/`OwnerChangedAmount()`: unici punti di transizione a Manual/Attested; `AfterOwnerSave` e l'attestazione li usano; comportamento invariato (test).
- **Economia M3 / sicurezza 4 (e2e gating): PARTIAL.** Già presenti e ora verdi (DB): Unverified → PendingReview/`AmountAssociationUnverified` senza osservazione; attestazione → Published; Conflict+modifica → Published; Verified → Published. Aggiunto `A_conflict_line_stays_pending_review_without_an_observation_and_a_verified_line_is_published`. Non esiste ancora un test unico Assemble → checkpoint → mapper → `PriceProjection` (l'associazione è impostata via SQL sulla bozza); non scritto: il helper `Sheet` è privato in `ReceiptSpatialAssociationTests`. Coperti separatamente: assemblatore, `AssociationOf`/mapper e policy.
- **Sicurezza nit (runbook): FIXED.** §6, §7 (output grezzo solo in diagnostica opt-in con TTL; checkpoint con `TranscriberText`/`AlternativeText`; backup oltre il TTL nel piano di cancellazione), §11 (scadenza/sweep, route diagnostiche volutamente fuori da `api-v1.json` D7, audit attestazione). Non toccati: P.IVA sintetica con checksum valido, cap globale di spazio.

## Test non eseguiti
Nessuno per motivi di ambiente. Non scritti: il test e2e unico descritto sopra.

## Rischi / domande aperte
1. Audit persistito dell'attestazione (tabella + migrazione) sì/no?
2. Il coordinatore deve ritargettare `ReceiptReferenceAssembler.MaxPromptBytes` (EVR1) e il test che lo usa.
3. `RunSweepAsync` (Program/Api, non mio) stampa ancora solo stage e oggetti: si può aggiungere `PurgedDiagnostics` al messaggio.
4. Il purge nello sweep avviene fuori dalla transazione con advisory lock dello sweep: è corretto (righe e oggetti propri), ma l'esecuzione concorrente con il job Quartz è idempotente (delete + not-found = ok).
