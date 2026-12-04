# X4 B3-fix verification (R7/R8 + R9-L16, R9-M2)

Scope: `df15dc4` (production, migration `20261203220747_X4PrintedHandleStoreSearch`, OpenAPI) and `873a0f9` (tests), against `docs/reviews/20261203-X4-final-backend-review.md` and R9-L16/R9-M2 of `docs/reviews/20261203-X4-final-frontend-review.md`. Read-only review: no build, no tests, no containers. The 713/713 result in the handoff was not re-run.

## Decisions

| ID | Verdict | Evidence | Sev |
|---|---|---|---|
| R7-M1 | OK | `RetailerKeyBackfill.cs:40-43` (Verified chains only, skip chains with a resolved collision item); `ProposalReview.cs:410-420` (collision item on a Deprecated record closable, `CollisionClosed`). Test: key-backfill collision test in `RetailerReviewFixTests.cs` (Reinstate + Deprecate, Deprecated store item closed, third run reports nothing and opens no item) | - |
| R7-M2 | OK | `SpendingEndpoints.cs:162` (`storeId`/`chainId` drill-down keeps `VerifiedStore` only). Test: A05 June block in `SpendingAndPriceDiagnosticsTests.cs` (deprecated sibling store: out of chain/store drill-down, keyset too, still in its printed group) | - |
| R7-M3 | OK | `RetailerFinalReviewTests.cs:21-72`: NewOwnerAsync; revocation gives `IdentitySuspended` + inactive observation; store-only reinstate stays pending; chain reinstate gives the same source and observation, count 1; `AssertPriceInvariantsAsync` twice | - |
| R7-L1 / R8-L2 | OK (residual) | `VerifiedStoreQuery.cs:14-16`, used at `ReceiptWorkflow.cs:243`, `StoreRelink.cs:52` and `:96-100` (store + chain FOR SHARE), `RetailerCatalog.cs:341` (GET/list/search/candidates), `CatalogRelink.cs:87,273`, `ProposalService.cs:258`, `SpendingEndpoints.cs:199`, `PriceSourceDiagnostics.cs:92`, `StoreResolver.cs:61`; projection SQL `PriceProjection.cs:357` uses the same predicate. Test `RetailerFinalReviewTests.cs:77-127`. Residual: `MarketQuery.cs:55` still `s.IsVerified` with no chain status check (see N3). Spending and diagnostics are not tested with a suspended chain. Curator alias paths `AliasCatalog.cs:63,110` and `CommercialCatalog.cs:332` check only that the store exists (pre-existing, curator-only, not in the decision list) | low |
| R7-L2 / R8-I1 | OK | Migration `:63-84`: key and handle can change only when the version matches `^pmk[1-9][0-9]{0,3}$` and is strictly higher (or the old version is NULL); a NULL new version is refused (the regex gives NULL). Checks at `:86-96`. The backfill selects `version IS NULL OR superseded`. Test `PrintedMerchantKeyMigrationTests`: same-version rekey, handle-only change, downgrade, NULL and malformed versions refused; pmk2 allowed once; backfill does not downgrade; a key without a handle is refused | - |
| R7-L3 | OK | `RetailerMigrationTests.cs:19-26` (`Released = OrProviderSettings`), `:44-60` (stores and published revisions on the released schema) → `MigrateAsync()` → both backfills run twice (`SearchTexts`, keys, handles, idempotent) | - |
| R7-L4 | OK (no test) | `NonEconomicRevision.cs:34`. The path cannot be reached through the API; the decision did not require a test | info |
| R7-L5 | OK | `StoreRelink.cs:73` uses `NonEconomicRevision.Fingerprint` (the duplicate is removed); `PersonalPriceEndpoints.cs:146` always uses DiscountFacts. Test: promotion coherence over 9 discount shapes | - |
| R7-L6 | OK | No code change needed (wording accepted) | - |
| R7-L7 | OK | Revocation test moved to `NewOwnerAsync`; the try/finally is removed | - |
| R8-L1 (handle) | OK | `PrintedMerchantKey.cs:47-57`; stamped in `ReceiptRecords` and on SaveChanges; migration `:48-58` computes the same formula in SQL; output only at `ReceiptHistory.cs:94` and `SpendingEndpoints.cs:208`; input check `SpendingEndpoints.cs:137`. Grep: no other place in Api emits `PrintedMerchantKey`; logs print counts only. Index `(workspace_id, printed_merchant_handle)` is non-unique, which is correct (one group spans many revisions). Tests: A05 (`DoesNotContain "pmk1:"`, raw key → 422, peer handle differs), AuthorizationMatrix peer probe, SQL handle = C# handle including non-ASCII | - |
| R8-L1 (POST search) | OK | `RetailerEndpoints.cs:96-101` and `:36-41`; `BoundedJsonBody.cs:16-39` (4 KiB, bound applied to declared length and to bytes read); `[JsonUnmappedMemberHandling(Disallow)]`; CSRF from `CookieAntiforgeryFilter` (`BasketIdentity.cs:257-283`) on the api group, the same as other POST reads; `CatalogRead` policy; `q` ≤ 200, cursor ≤ 1024, limit 1..100. Tests: 413 (declared and chunked), 400 (malformed, unknown member, `null`), 415, missing token refused, legacy GET gone. GET `/stores/search` was not in `v0.1.0-beta.1`, so removing it breaks no released contract | - |
| R8-L3 | OK | `ProposalReview.cs:246-253` (`legal_entity_country_mismatch` with `key`, compares against `store.Country ?? chain country`); `Describe` shows the operator. Test `RetailerFinalReviewTests.cs:132-179` (legal entity proposed in the bundle and existing one; rollback checked) | - |
| R8-L4 | PARTIAL | Implementation OK: `StoreSearchText.cs`; one `LIKE %w% ESCAPE` on `search_text` at `RetailerCatalog.cs:162`; GIN `gin_trgm_ops` index `ix_stores_search_text_trgm`; words under 2 characters ignored; at most 8 words. Gap: the index test (`RetailerFinalReviewTests.cs:268-273`) runs EXPLAIN on hand-written SQL, not on the query the endpoint emits (see N1). The decision lists a name in the column, but `Store` has no name field: the column holds address, city, postal code and code, the same set as before | low |
| R8-L5 | OK | `PersonalPriceEndpoints.cs:120-165`. Traced below. Test: 2,250 non-matching lines give an empty page with a cursor, then the match and the end | - |
| R8-I2 | OK | `ReceiptWorkflow.cs:249-256`: store kept and NameKey changed → `MismatchAsync` against the chain of the kept store. Test `RetailerFinalReviewTests.cs:184-207` | - |
| R9-L16 | OK (backend) | `PriceComparison.cs` enum with `JsonStringEnumConverter`; `MarketContracts.cs:36`; `MarketQuery.cs:84`; OpenAPI `PriceNotComparable`. Test: `Every_not_comparable_outcome_is_a_typed_reason` (all 7 values reachable). Frontend `src/frontend/src/app/prices/market.ts:74` is still keyed by the old English sentences, so every reason falls back to the generic text; typecheck does not catch this (F3 scope) | low (FE) |
| R9-M2 | OK | `RetailerCatalog.cs:181-195` keyset on `(canonical_name, id)`, with the same SQL comparison as the ORDER BY; `RetailerEndpoints.cs:36-41`. Test `RetailerFinalReviewTests.cs:212-255` (2 pages, country filter, invalid cursor/limit/country, unknown member 400, GET unchanged) | - |

### R8-L5 trace (scan budget)
- Each chunk reads `min(200, 2000 - scanned)` rows. When that reaches 0 the budget is spent and the cursor is the last row read. The position is always set at that point, because scanned > 0 and the early break on a full page does not apply.
- A full page continues from the last returned item. Row take+1 is read again on the next request: nothing is skipped or duplicated.
- `rows < chunk`, or 0 rows, means the history is exhausted: the cursor is null.
- Every iteration either advances the position or exits, so there are at most 11 rounds and no infinite loop.
- The exact-in-SQL path (no promo filter, or `promo=no`) has no budget. It stays bounded only while the SQL `Discounted` predicate agrees with DiscountFacts; the R7-L5 test guards that.

### Migration safety (beta.1 → X4Retailers → X4PrintedMerchantKey → X4PrintedHandleStoreSearch)
- Handle fill:
  - The SQL fill runs inside the migration transaction with the guard disabled.
  - On a beta.1 database it updates 0 rows. The C# backfill later writes key, handle and version together.
  - The check constraints are added after the fill.
- Rows keyed earlier get the identical handle (tested). Running the backfill twice is idempotent (tested).
- `Down()`:
  - restores the X4PrintedMerchantKey guard;
  - drops the constraints, indexes and columns;
  - recreates the key index.
  - These steps are consistent with the `Down()` of X4PrintedMerchantKey.
- Snapshot: it contains both check constraints and both new indexes.

### Ledger and price invariants
- No ledger code changed.
- Relink locks the store and its chain FOR SHARE, under the shared catalog gate. Suspension and reinstatement take the gate exclusively, so the lock order cannot deadlock.
- Withdrawal on suspension and a single restore on reinstatement are covered by the R7-M3 test.

## New defects
Critical, high, medium: none.

- **N1 (low, test gap).** No test would fail if the store search predicate at `RetailerCatalog.cs:162` regressed. Example: revert it to an `ILike` OR across `NormalizedAddress`, `City`, `PostalCode` and code. Every functional search test still passes, and the EXPLAIN test still passes because it does not run the query the endpoint emits. Fix: assert on the generated SQL (for example via `ToQueryString()` on the same IQueryable), or run EXPLAIN on the logged command.
- **N2 (low).** The search text has no version. Backfill step 4 (`RetailerKeyBackfill.cs:114-124`) fills only NULL rows. Scenario: a later change to `StoreSearchText.Of` or `AddressNormalizer.SearchWords` (for example how store codes are folded) is made without bumping `AddressNormalizer.Version`. Existing rows keep the old text, and query words in the new form stop matching them, with no error. Fix: add a version column, or null `search_text` in the migration that ships a rule change.
- **N3 (info).** `MarketQuery.cs:55` filters on `s.IsVerified` and does not check the chain status. This is not a live bug: `IdentityChangedAsync` deactivates observations synchronously under the exclusive gate, and R7-M3 covers that. But the market read does not use the one-predicate rule.
- **N4 (info).** The guard enforces only that the version increases. It does not check that `handle = f(workspace_id, key)`. With raw SQL and a higher version, any 22-character handle can be written. This is defense-in-depth only: the application always derives both from one function.

## Not verified
- Build and test results (not run, per instruction).
- The frontend working tree, which is outside these commits. The three `searchStores` call sites already send `body`; `market.ts` is not yet re-keyed.

Verdict: APPROVE. There are no critical or high findings. N1 and the R9-L16 frontend follow-up should be fixed before G-gate evidence.

## Decisioni del coordinatore (pacchetto B4-fix, backend; R9-L16 frontend in F3-fix fase 2)
| ID | Decisione |
|---|---|
| N1 | Test sulla query generata dall'endpoint (SQL emesso o EXPLAIN del comando reale): deve usare `search_text` con l'indice trigram |
| N2 | Versione della regola del testo di ricerca persistita (o legata a `AddressNormalizer.Version`); il backfill ricalcola le righe con versione diversa; test |
| N3 | `MarketQuery` usa il predicato condiviso store+chain verificati |
| Residuo R7-L1 | Test spesa e diagnostica con chain sospesa; percorsi curatore alias (`AliasCatalog`, `CommercialCatalog`) usano il predicato condiviso con 422 coerente |
| N4 | Accettato: difesa in profondità non necessaria, handle e chiave derivati da un'unica funzione applicativa |
| R7-L4 | Accettato senza test diretto (ramo non raggiungibile dall'API) |
