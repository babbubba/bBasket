# Handoff GEO-INT-publication-hold-n1 / rilievo N1 della ri-review della PR #4 / subagent

- Timestamp UTC: 2026-12-10
- Parent session ID / task packet path: sessione coordinatore GEO (packet nel messaggio del coordinatore, nessun file)
- Handoff file destination and transfer to coordinator (source + canonical path): `docs/handoffs/20261210-GEO-INT-publication-hold-n1.md` sul branch `feature/geo-int-publication-hold`
- Active lock paths / claimed UTC: nessuno
- Autore/role (coordinator/subagent): subagente sviluppatore
- Requested / actual model ID and effort (Unknown if not exposed), profile, routing reason: richiesto non specificato / effettivo claude-opus-5-5, effort Unknown
- Escalation (prior attempts, cause, next model) / delegation count: nessuna / 0
- Usage metrics: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD (or uncommitted diff): `feature/geo-int-publication-hold` in `.claude/worktrees/geo-int-publication`; start `77ddf57`; end: il commit che contiene questo handoff
- Assigned task, R IDs, gate, owner: N1 (MEDIA) della [ri-review](../reviews/20261209-GEO-INT-publication-hold-review.md#ri-review-delle-correzioni-2026-12-10-delta-659a0cc77ddf57)
- Stato proposto: REVIEW (correzione completa e verificata)
- Handoff precedenti consultati: `20261209-GEO-INT-publication-hold-fixes.md`, `20261209-GEO-INT-publication-review.md`
- Spec/ADR e versione consultate: ADR-36 con addendum (inclusa la conferma del committente del 2026-12-10), runbook §13

## Scope e risultato

Con `PricePublication:TrustExtractedAmounts=false` una riga prodotto resta `PendingReview` con il nuovo motivo `AdjustmentPublicationSuspended` (azione: nessuna) quando:
- le è collegato un componente diverso dal suo `Base` e dagli sconti (direttamente o come figlio del suo `Base`), per esempio un `Rounding`; gli sconti restano `DiscountPublicationSuspended`;
- oppure il netto valutato differisce dall'importo mostrato `ManualLineAmount ?? PrintedAmount` (un importo mostrato mancante trattiene: fail-closed).

Per queste righe nessuna attestazione è proposta (`amountAttestationAvailable=false`, niente `sharedPrice`) né accettata (409 `price_held_for_adjustment`). Con `true` il comportamento è invariato (`eligibility-v2`).

## Modifiche

- Dominio: `PriceSourceFacts.ShownAmount`, `OtherLineComponents`; regola in `PricePublicationPolicy.Decide` dopo quella degli sconti; motivo in `PriceSourceReasons` (`All`, advice `NoAction`).
- API: `DiscountFacts.HasOtherComponents` e `AdjustedLines` (sostituisce `DiscountedLines`); `LoadAsync` e `DraftComponentsAsync` caricano tutti i tipi di componente; proiezione, attestazione, vista bozza e vista revisione (quest'ultima confronta anche netto e importo mostrato).
- Rinomina del campo non ancora rilasciato `sharedPriceHeldForDiscount` → `sharedPriceHeldForAdjustment` e del codice 409 `price_held_for_discount` → `price_held_for_adjustment` (PR #4 non unita: nessun client esterno). OpenAPI e SDK rigenerati.
- Frontend: etichetta del motivo in `price-text.ts`, nota «Riga con sconto o arrotondamento» nel blocco della riga.
- Invariante SQL (test e runbook §13): `c.kind <> 'Base'` al posto di `c.kind = 'Discount'`.
- Addendum ADR-36: punto «Altri componenti di riga»; la riga di conferma del committente (`2e9f291`) è conservata. Runbook §13: righe con sconto o altro componente, motivo nella verifica.
- Committati anche la sezione «Ri-review» della review e l'handoff del revisore (controllati: nessun dato personale né credenziale).

## Test

| Comando | Ambiente | Exit | Esito |
|---|---|---|---|
| Test nuovi con la correzione neutralizzata (regola e `HasOtherComponents` disattivati temporaneamente) | PostgreSQL 18.7 usa e getta `bbasket-pubn1-pg` | 1 | 6/6 falliti come atteso (PostgresTheory Rounding −1,80 e +0,40; theory di policy) |
| `dotnet test tests/bBasket.Api.Tests --filter PriceGating\|PricePublicationPolicy\|EvOpsReview\|MarketPrice\|PricePublicationOptions\|ReceiptAmountIntegrity\|PriceSourceAdvice\|Extraction.Integrity\|SpendingAndPriceDiagnostics` | idem | 0 | 229 superati, 26 ignorati (difetti noti PR #5) |
| `dotnet build src/backend/bBasket.sln -c Release -warnaserror` | .NET 10 SDK | 0 | 0 avvisi |
| `dotnet test src/backend/bBasket.sln -c Release --no-build` | PostgreSQL usa e getta | 0 | 1400 superati, 26 ignorati, 0 falliti |
| `npm run api:check`, `lint`, `typecheck`, `build` | Node 26 | 0 ciascuno | |

Test nuovi: `PriceGatingTests.Suspended_mode_keeps_a_line_with_a_rounding_private_and_the_option_lifts_it` (Rounding −1,80 e +0,40: vista trattenuta, 409, nessun audit, conferma riconciliata con fonte `AdjustmentPublicationSuspended`, mercato vuoto per un altro workspace, invariante; opzione accesa → pubblicato il netto, spenta → stessa osservazione disattivata); `PricePublicationPolicyTests.Suspended_mode_holds_a_line_whose_net_is_not_the_amount_the_owner_vouched_for` (4 casi) e `..._when_the_caller_does_not_say_which_amount_it_shows`.

Omessi: verifica nel browser (cambiano solo un testo e il nome di un campo; il blocco era già verificato a 1440 e 390 px nel giro precedente).

## Rischi e next step

- Una riga `Verified`/`NotAssessed` con netto diverso dall'importo stampato per qualunque altro motivo ora resta privata con `false` anche se nessun componente extra è visibile: è la scelta fail-closed chiesta.
- Next: review mirata di N1 e merge della PR #4 da parte del coordinatore.
