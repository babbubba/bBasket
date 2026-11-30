# T16 — Conferma, revisioni e annullamento

M2, R-03/R-08/R-09/R-14. G1 PASS, esecuzione fake/manuale autorizzata. [Task T16](../execution/tasks/M2.md#t16) · [Ledger T15](T15-ledger.md) · [Intake T13](T13-receipts.md)

## Contratto HTTP v1

Tutte le route richiedono workspace risolto dal server, rispettano la sessione cookie e rispondono con cache privata `no-store`. ID fuori workspace danno 404. Le mutazioni richiedono antiforgery, `If-Match` e `Idempotency-Key`. La chiave con lo stesso payload normalizzato restituisce status, Location, ETag e corpo originali. Cambi di versione della bozza o del documento danno 412.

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
- La nuova revisione congela header, frammenti, righe, componenti, evidenze e pagamenti. Le chiavi interne si rimappano e gli ID logici delle righe mantenute restano stabili. `lineage` accetta tuple `{ oldLineIdentityId, newLineIdentityId, relation, reason }` con Split, Merge o Replacement, con appartenenza rispettivamente a revisione precedente e nuovo snapshot.
- Revise apre il pubblicato come bozza distinta. Reprocess apre una nuova bozza con gli originali esistenti e conserva la bozza precedente come Superseded, consultabile per confronto. Il pubblicato resta leggibile durante il lavoro. Void e cancel invalidano i job attivi nella transazione del documento incrementando il fence, poi chiedono l'interruzione Quartz.
- Una fonte privata per riga prodotto e revisione usa `price-rule-v1`. Una correzione o un void ritira le fonti precedenti. In M2 le fonti restano pending o ineligible, senza pubblicazione nel mercato.

## Evidenze in corso

SDK .NET 10.0.404 e PostgreSQL 18.7 isolati. Fixture sintetiche con cookie Identity, scope A/B e job Quartz.

| Verifica | Risultato |
|---|---|
| Restore locked e build SDK | Exit 0, 0 warning e 0 errori |
| `dotnet test --filter FullyQualifiedName~ReceiptPublicationTests` su copia container con migrazione provvisoria | Exit 0. Passed 3, Failed 0, Skipped 0. Conferma/replay/storia e Split, grant Discrepancy, reprocess e void fence |
| Migrazione ufficiale e coverage dell'estrattore | In attesa dello snapshot T14 integrato |

[Test HTTP](../../tests/bBasket.Api.Tests/ReceiptPublicationTests.cs)
