# T16 — Conferma, revisioni e annullamento

M2, R-03/R-08/R-09/R-14. G1 PASS, esecuzione fake/manuale autorizzata. [Task T16](../execution/tasks/M2.md#t16) · [Ledger T15](T15-ledger.md) · [Intake T13](T13-receipts.md)

## Contratto HTTP v1

Tutte le route richiedono workspace risolto dal server, rispettano la sessione cookie e rispondono con cache privata `no-store`. ID fuori workspace danno 404. Le mutazioni richiedono antiforgery, `If-Match` e `Idempotency-Key`. La chiave con lo stesso payload normalizzato restituisce status, Location, ETag e corpo originali. Una richiesta concorrente con la stessa chiave può ricevere 409 `idempotency_in_progress` con `Retry-After: 1`, poi il replay restituisce il risultato originale. Cambi di versione della bozza o del documento danno 412.

| Route sotto `/api/v1` | Contratto |
|---|---|
| `GET /receipts?limit&cursor` | `{ items, nextCursor }`. L'elemento contiene receipt ID/versione, stato, pointer bozza/pubblicato, commerciante e data. Max 50 |
| `GET /receipts/{receiptId}/drafts/{draftId}/review` | ETag bozza, `draftVersion`, `basePublishedRevisionId`, `status`, `coverageComplete`, `canConfirmNormally`, `canConfirmWithException`, `mayConfirmDiscrepancy`, importi decimali e `issues` |
| `POST /receipts/{receiptId}/drafts/{draftId}/confirm` | ETag bozza. `{ basePublishedRevisionId?, mode?, reason?, coverageAttestation?, lineage? }`. `mode` predefinito Normal e valore alternativo Discrepancy. 201 verso la revisione con ETag receipt e `{ receiptId, receiptVersion, revisionId, revisionNumber, reconciliationStatus }` |
| `GET /receipts/{receiptId}/revisions?limit&before` | `{ receiptId, receiptStatus, publishedRevisionId, items, nextBefore }`, ordinato per numero revisione decrescente. Max 50 |
| `GET /receipts/{receiptId}/revisions/{revisionId}` | Stato receipt, pointer corrente, numero e revisione precedente, esito contabile, header, dovuto e scostamento, linee con importi netti, originali, pagamenti e lineage |
| `POST /receipts/{receiptId}/revise` | ETag receipt e `{ reason }`. Crea la nuova bozza dal pubblicato. 201 verso bozza |
| `POST /receipts/{receiptId}/reprocess` | ETag receipt e `{ reason }`. Nuova bozza Processing con originali. 202 verso job |
| `POST /receipts/{receiptId}/drafts/{draftId}/cancel` | ETag bozza e `{ reason }`. 200 verso receipt, annulla solo il lavoro corrente |
| `POST /receipts/{receiptId}/void` | ETag receipt e `{ reason }`. 200 verso receipt, documento terminale e storico consultabile |

`revise` e `reprocess` restituiscono ETag receipt e `{ receiptId, receiptVersion, draftId, draftVersion, publishedRevisionId, jobId, previousDraftId }`. Cancel e void restituiscono `{ receiptId, receiptVersion, status, publishedRevisionId, workingDraftId }`. La vista bozza aggiunge `basePublishedRevisionId` e `previousWorkingDraftId`. Un 422 di conferma con codice `confirmation_requires_review` include la vista review in `review`. Tutti gli importi esposti sono stringhe decimali.

## Comportamento

- Conferma valuta il ledger T15 sotto lock di receipt e bozza, con expected version e base revision. Per le linee manuali produce componenti solo da frammenti Manual e importi espliciti. Il grant Discrepancy è riletto e bloccato fino al commit. Identità e campi obbligatori restano verificati anche sull'eccezione.
- La copertura AI richiede il riepilogo T14 completo dello stesso workspace, scontrino, bozza e versione applicata. Un edit rende obsoleta quella copertura. L'utente può attestare esplicitamente la copertura della versione modificata e l'audit conserva l'attestazione. L'inserimento manuale con fonti interamente manuali e senza job mantiene la copertura manuale.
- Il ledger conserva come fonte primaria l'importo stampato di una riga raggruppata quando l'evidenza contiene un frammento del tipo economico corrispondente. Le evidenze aggiuntive escludono la fonte primaria già contata. Il testo stampato e l'ordine delle evidenze restano nello snapshot. L'estrazione espone la copertura complessiva, perciò la somma dei pagamenti estratti è disponibile e la completezza fiscale dei pagamenti resta non attestata.
- La nuova revisione congela header, frammenti, righe, componenti, evidenze e pagamenti. Le chiavi interne si rimappano e gli ID logici delle righe mantenute restano stabili. `lineage` accetta tuple `{ oldLineIdentityId, newLineIdentityId, relation, reason }` con Split, Merge o Replacement, con appartenenza rispettivamente a revisione precedente e nuovo snapshot.
- Revise apre il pubblicato come bozza distinta. Reprocess apre una nuova bozza con gli originali esistenti e conserva la bozza precedente come Superseded, consultabile per confronto. Il pubblicato resta leggibile durante il lavoro. Void e cancel invalidano i job attivi nella transazione del documento incrementando il fence, poi chiedono l'interruzione Quartz.
- Una fonte privata per riga prodotto e revisione usa `price-rule-v1`. Una correzione o un void ritira le fonti precedenti. In M2 le fonti restano pending o ineligible, senza pubblicazione nel mercato.
- `20261130133335_T16ReceiptPublication` aggiunge i riferimenti privati alla bozza di origine e alla bozza precedente, più l'audit lifecycle. Le FK composite vincolano workspace e receipt. Il trigger PostgreSQL protegge gli eventi di audit dalle modifiche.

## Evidenze del 30 novembre 2026

SDK .NET 10.0.404, EF Core CLI 10.0.15 e PostgreSQL 18.7 in container isolati. `BBASKET_TEST_POSTGRES` punta a un database disponibile soltanto sulla rete di test. Fixture sintetiche con cookie Identity, scope A/B, job Quartz e provider fake.

| Comando | Exit | Risultato |
|---|---:|---|
| `dotnet restore src/backend/bBasket.sln --locked-mode` | 0 | Restore con lock file del repository |
| `dotnet build src/backend/bBasket.sln --no-restore` | 0 | Zero warning e zero errori |
| `dotnet test src/backend/bBasket.sln --no-restore --filter 'FullyQualifiedName~ReceiptPublicationTests\|FullyQualifiedName~ReceiptExtractionTests\|FullyQualifiedName~ApiSmokeTests'` | 0 | 14 pass, zero errori e zero skip |
| `dotnet test src/backend/bBasket.sln --no-build --no-restore` | 0 | 54 pass, zero errori e zero skip, migrazione definitiva applicata da database vuoto |
| `dotnet ef migrations has-pending-model-changes --project src/backend/bBasket.Infrastructure --startup-project src/backend/bBasket.Api --no-build` | 0 | Snapshot coerente con il modello |
| `dotnet ef database update` con target `20261130121000_T14ReceiptExtraction`, poi `20261130133335_T16ReceiptPublication` | 0 / 0 | L'upgrade conserva `working_draft_id`, versione `1` di scontrino e bozza e nome della bozza sintetica. Il nuovo riferimento è nullo per il dato preesistente e il trigger audit è attivo |
| `git diff --check` | 0 | Diff senza problemi di whitespace |

I test verificano conferma manuale e da estrazione fake quadrata, stale 412, copertura obsoleta 422 e attestazione registrata, concorrenza e replay senza doppia pubblicazione, isolamento A/B, grant Discrepancy, rettifica e lineage Split/Merge, storico e fonti private, reprocess 202 con job URL, recupero dopo fallimento, void terminale e incremento della generazione di un job Running. OpenAPI espone 201 per conferma con gli header di versione e idempotenza e 202 per reprocess.

Sparky live e il probe standalone di kill/recovery restano fuori da questa esecuzione. I test HTTP usano failure e retry fake e verificano direttamente lo stato del fence dopo la cancellazione.

[Test pubblicazione](../../tests/bBasket.Api.Tests/ReceiptPublicationTests.cs) · [Test estrazione](../../tests/bBasket.Api.Tests/ReceiptExtractionTests.cs) · [Test OpenAPI](../../tests/bBasket.Api.Tests/ApiSmokeTests.cs)
