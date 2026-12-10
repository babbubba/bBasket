# Handoff GEO-INT-publication-hold / sospensione fail-closed della pubblicazione automatica dei prezzi / subagent

- Timestamp UTC: 2026-12-09
- Parent session ID / task packet path: sessione coordinatore GEO (packet nel prompt, nessun file)
- Handoff file destination and transfer to coordinator: `docs/handoffs/20261209-GEO-INT-publication-hold.md`, committato sul branch `feature/geo-int-publication-hold`
- Active lock paths / claimed UTC: nessuno
- Autore/role: subagente sviluppatore
- Requested / actual model ID and effort: richiesto non specificato / effettivo claude-opus-5-5, effort Unknown
- Escalation / delegation count: nessuna / 0
- Usage metrics: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD: `feature/geo-int-publication-hold` in `.claude/worktrees/geo-int-publication`, da origin/dev cc17bd2; end HEAD = commit di questo handoff (vedi `git log`)
- Assigned task, R IDs, gate, owner: GEO-INT, §3.2 di `docs/reviews/20261209-GEO-INT-price-publication.md` (interruttore fail-closed fino alla chiusura di R1, R2, R3); nessun gate; owner coordinatore
- Stato proposto: REVIEW (implementazione completa e verificata; serve review e integrazione su dev da parte del coordinatore)
- Handoff precedenti consultati: `20261209-GEO-INT-publication.md`
- Spec/ADR e versione consultate: ADR-36 (`docs/adr/DECISIONS.md`), WORKFLOW «Integrazione e pulizia Git», runbook operations

## Scope e risultato

**Obiettivo (istruzione del committente 2026-12-09):** impedire la pubblicazione automatica di importi potenzialmente errati fino alla chiusura di R1–R3, mantenendo il collaudo con verifica manuale. Non-scope: variante con spunta unica alla conferma (non implementata, come richiesto), tre assi della §5 (serve ADR), correzione di R1–R3.

| Criterio | Esito | Prova |
|---|---|---|
| Opzione di solo deploy `PricePublication:TrustExtractedAmounts`, default false | PASS | `PricePublicationOptions`, `PricePublicationOptionsTests` (default false, binding true/false, valore non booleano blocca l'avvio) |
| Con false: pubblicano solo Manual/Attested; Verified e NotAssessed `PendingReview/AutomaticPublicationSuspended` | PASS | `PricePublicationPolicyTests` (sezione addendum), `PriceGatingTests.Suspended_extracted_amounts_reach_the_market_only_after_the_owner_attests_them_line_by_line` |
| Attestazione riga per riga anche su Verified/NotAssessed (solo righe prodotto) | PASS | `PriceGatingRuleTests.With_the_automatic_publication_suspended_…`, PostgresFact sopra, `A_suspended_attestation_belongs_to_its_amount_…` |
| Con true: identico a eligibility-v2 | PASS | `With_the_option_on_every_decision_is_exactly_the_eligibility_v2_one`; tutti i test v2 esistenti girano con l'opzione accesa nella fixture |
| Backfill applica l'opzione e il ritorno indietro riattiva la stessa osservazione | PASS | `The_option_reaches_existing_prices_on_the_next_backfill_…` + prova CLI `--backfill-prices` su stack isolato (sotto) |
| Invariante SQL: nessuna fonte Published su importo senza parola del proprietario (opzione spenta) | PASS | `AssertOnlyOwnerAmountsPublishedAsync` |
| Nessuna migrazione, API solo additiva, campo calcolato dal server, OpenAPI e SDK rigenerati | PASS | `amountAttestationAvailable` in `ReceiptLineView`; `api:check` exit 0 |
| Etichetta italiana del motivo | PASS | `price-text.ts` |
| Addendum ADR-36 e runbook | PASS | `DECISIONS.md` (addendum 9 dicembre), `operations.md` §13 |
| Opzione arriva al container nel compose della demo senza modifiche | PASS | `docker compose config` e `docker inspect` (sotto) |
| UI della riga da attestare a 1440, 390, 375 px | PASS | stack isolato, Chromium headless (sotto) |

### Percorsi che rendono attiva un'osservazione (verificati)

L'unico scrittore di fonti `Published` e di osservazioni attive è `PriceProjection.ReevaluateAsync` (grep: nessun altro `INSERT`/`UPDATE … is_active = true` su `pricing.price_observations`, nessun riferimento alla proiezione in Infrastructure/worker). L'opzione è letta lì una volta per valutazione e passata a `PricePublicationPolicy.Decide`.

| Percorso | Chiamante | Verifica |
|---|---|---|
| Conferma | `ReceiptPublicationWorkflow` → `RevisionPublishedAsync` | PostgresFact |
| Concessione dell'opt-in (backfill + rivalutazione) | `ContributionService` → `AuthorizationChangedAsync` | PostgresFact |
| `--migrate` / `--backfill-prices` | `Program.cs` → `BackfillAllAsync` → `AuthorizationChangedAsync` | prova CLI su stack isolato (true → Published, default → held con osservazione disattivata, true → stessa osservazione riattivata) |
| «Rivaluta» del proprietario | `PriceSourceDiagnostics` → `ReevaluateReceiptsAsync` | PostgresFact |
| Approvazione/riattivazione di prodotto, formato, negozio, catena; merge | `ProposalReview`, `CatalogRevocation`, `CatalogMerge` → `IdentityChangedAsync` | `MarketPriceTests.With_the_automatic_publication_suspended_a_reinstated_identity_republishes_only_owner_entered_amounts` (reinstate) |
| Relink prodotto/negozio | `NonEconomicRevision`/`StoreRelink` → `RevisionPublishedAsync`/`ReevaluateAsync`; l'associazione è copiata, quindi Verified resta sospesa | lettura del codice (stessa valutazione) |
| Worker/recovery Quartz, fine elaborazione | nessuna chiamata alla proiezione (`ProcessingJobStore` lascia la bozza `NeedsReview`) | grep |
| Riattivazione di osservazioni esistenti | solo in `ReevaluateAsync` quando la decisione è Published | PostgresFact + prova CLI |

Attestazione e modifica: un importo cambiato dopo l'attestazione rende la riga `Manual` (parola del proprietario sul nuovo importo); un risalvataggio identico mantiene `Attested`. Una nuova elaborazione crea una bozza nuova senza copiare le righe (`ReceiptPublicationWorkflow`, ramo reprocess), quindi nessuna attestazione sopravvive: verificato leggendo il codice, non con un test end-to-end. La UI offre solo il pulsante per riga «Confermo l'importo» con l'importo mostrato; l'endpoint accetta una riga per richiesta. Nessuna attestazione di massa.

## Modifiche

Commit (oltre a quello di questo handoff):
- `49ace69` docs: analisi della pubblicazione, sonda e handoff dell'analista (prima non tracciati; controllati, senza dati personali né credenziali).
- `2d73a03` feat(prices): dominio (`PriceSourceFacts.ExtractedAmountsTrusted`, `OwnerVouched`, `Attest(…, extractedAmountsTrusted)`, motivo `AutomaticPublicationSuspended` con consiglio `ReviewReceipt`), `PricePublicationOptions` + `ValidateOnStart`, `PriceProjection`, `ReceiptAmountAttestation.OutcomeFor` (condiviso da endpoint e vista), `ReceiptLineView.AmountAttestationAvailable`, `ReceiptWorkflow`/`ReceiptHistory`, `compose.yaml` e `deploy/release/compose.yaml` (`PricePublication__TrustExtractedAmounts: ${BBASKET_PRICE_TRUST_EXTRACTED_AMOUNTS:-false}` su **migrate** e **api**), test.
- `332bbc5` feat(receipts): OpenAPI e SDK rigenerati; UI (`receipt-detail.ts`, `receipt-lines.*`, `price-text.ts`).
- `019f2a8` docs: addendum ADR-36, runbook §13.

Scelte: `RuleVersion` invariata (`eligibility-v2`); la sospensione riguarda solo righe prodotto (le altre tengono la regola v2); nella UI le righe sospese non sono «da verificare» (marcatore «?» con lo stile rosso di errore, chip «Prezzo da confermare», nessun flag nel filtro; tono e diciture corretti dopo la review indipendente, vedi `20261209-GEO-INT-publication-hold-fixes.md`), le righe Unverified/Conflict restano avvisi. Il compose passa l'opzione anche a `migrate` perché il suo backfill rivaluta tutte le fonti; una voce in `ai.env` è sovrascritta dal default sicuro (verificato).

## Test ed evidenze

| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| `dotnet build src/backend/bBasket.sln -c Release -warnaserror` | .NET SDK 10.0.404 | 0 | 0 avvisi, 0 errori | console |
| `dotnet test src/backend/bBasket.sln -c Release --no-build` con `BBASKET_TEST_POSTGRES` | Postgres usa e getta `bbasket-pubhold-pg` (postgres:18.7, 127.0.0.1 porta casuale) | 0 | 1326/1326, 0 ignorati | log in scratchpad |
| filtri mirati `PricePublicationPolicyTests`, `PriceGatingRuleTests`, `ReceiptAmountIntegrityTests`, `PriceSourceAdviceTests` | idem | 0 | 81/81 | console |
| `PriceGatingTests` / `MarketPriceTests` / `PricePublicationOptionsTests` | idem | 0 | 11/11, 10/10, 5/5 | console |
| `npm run lint` / `typecheck` / `api:check` / `build` (src/frontend) | Node 26.13.0, npm 11.20.0 | 0 / 0 / 0 / 0 | ok | console |
| `docker compose -f compose.yaml config` senza variabile, con `BBASKET_PRICE_TRUST_EXTRACTED_AMOUNTS=true`, con la voce solo in `ai.env`; idem `deploy/release/compose.yaml` | Docker Compose locale | 0 | `"false"` su migrate e api; `"true"` con la variabile; `"false"` con la sola voce in ai.env | console |
| Stack isolato `bbasket-pubhold` (compose.yaml + override nello scratchpad, immagini `bbasket-pubhold-*:local`, AI fake, porta 127.0.0.1:58791, subnet 172.30.247.0/24), `docker inspect` dell'api | Docker | 0 | `PricePublication__TrustExtractedAmounts=false` nel container | console |
| UI: Chromium 156 headless via playwright-core, login reale, scontrino sintetico (3 righe: Verified, Unverified, Manual; associazioni impostate via SQL sulla bozza) | stack isolato | 0 | 1440: riga Verified «?» + blocco «Importo da confermare per i prezzi condivisi», riga Unverified «!» «Importo da verificare»; 390 e 375: chip «Prezzo da confermare»/«Importo da verificare», foglio con il pulsante, nessuno scroll orizzontale (0 px); attestazione dal foglio a 375 → «Importo confermato» | PNG privati nello scratchpad, non committati |
| Conferma via API dopo l'attestazione | stack isolato | 0 | riga Attested e riga Manual `Published` con osservazione attiva, riga Unverified `PendingReview/AmountAssociationUnverified`; 1 riga di audit | SELECT |
| `docker compose run --rm migrate --backfill-prices` con true / default / true / default su una riga Verified confermata | stack isolato | 0 | Published (oss. X) → PendingReview/AutomaticPublicationSuspended (X inattiva) → Published (stessa X attiva) → di nuovo sospesa | SELECT |

Test non eseguiti: end-to-end di una nuova elaborazione dopo un'attestazione (verificato solo leggendo il codice); test frontend unitari (non esistono nel progetto); verifica nel browser in tema scuro e a 1920/768 px; Chrome di sistema non disponibile (usato Chromium con `ignoreHTTPSErrors` sul solo stack locale). Nessuna chiamata AI, nessuna foto reale, solo dati sintetici.

## Blocchi/rischi

- Residuo (chiuso dalla correzione F2 della review, vedi `20261209-GEO-INT-publication-hold-fixes.md`): sconti di riga/documento non hanno un'associazione propria e concorrono al netto della riga attestata.
- Con l'opzione spenta tutte le righe estratte richiedono un clic per riga per entrare nel mercato (scontrini lunghi: valutare la variante con spunta unica solo con decisione del committente).
- L'addendum ADR-36 registra l'istruzione del committente del 2026-12-09; il coordinatore deve confermarlo nel registro decisioni.
- Al primo deploy con questa versione, `migrate` disattiva le osservazioni nate da righe Verified/NotAssessed (nella demo oggi 0 osservazioni).
- Pulizia: stack `bbasket-pubhold` rimosso con i volumi, immagini `bbasket-pubhold-*:local` rimosse, container `bbasket-pubhold-pg` fermato (`--rm`), segreti e script temporanei dello scratchpad cancellati. Container e immagini della demo e di altri agenti non toccati.

## Ripresa

Prossimo passo (coordinatore): review del branch `feature/geo-int-publication-hold`, integrazione su `dev` secondo WORKFLOW, aggiornamento di TASKBOARD/LATEST, deploy della demo (nessuna variabile da impostare per il default sicuro). Non rifare: analisi §1–§2 della review, misure R1–R3.

Checklist: diff reviewed sì; tests recorded sì; secrets excluded sì; handoff persisted sì; coordinator notified tramite il report finale.
