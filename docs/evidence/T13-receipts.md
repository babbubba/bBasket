# T13 — Acquisizione e bozza scontrino

M2, R-04/R-08. Base `1dab237`, G1 PASS ed eccezione fake/manuale. La migrazione additiva `20261130073717_T13ReceiptIntake` segue T10. [Task](../execution/tasks/M2.md#t13) · [Contratti M0](T04-M0-contracts.md#8-api-v1-e-freeze)

## Contratto HTTP v1

Tutte le route richiedono la sessione e il workspace risolti dal server. Le mutazioni cookie ereditano l'antiforgery. Risposte private `no-store`, ID estranei 404. `Idempotency-Key` vale per creazione, completamento e decisione duplicato. `If-Match` accetta la versione tra virgolette come `"2"`.

| Route sotto `/api/v1` | Richiesta e risposta |
|---|---|
| `POST /receipts` | `{ header?, lines? }`, key. 201 con `receiptId`, `draftId`, `draftVersion`, `jobId: null`, `duplicate`. Location bozza, ETag bozza |
| `POST /receipt-uploads/{uploadId}/complete` | `{ mode: "Manual" o "Ai", pageHashes: string[], receipt? }`, manifest SHA-256 in ordine di pagina. Key e If-Match dello staging. La modalità Manual accetta il payload facoltativo dello scontrino e restituisce 201. La modalità Ai accetta immagini e restituisce 202 con job e Location `/api/v1/jobs/{id}`. Lo staging associato a una bozza controlla anche la versione target congelata al suo avvio |
| `GET /receipts/{id}` | Stato, versione, `workingDraftId`, `publishedRevisionId`, ETag receipt |
| `GET /receipts/{receiptId}/drafts/{draftId}` | Header, linee ordinate, stato, allegati con URL privati, duplicato. ETag bozza dallo stesso snapshot |
| `PATCH /receipts/{receiptId}/drafts/{draftId}` | If-Match bozza e `{ header?, lines? }`. Sostituisce ciascuna sezione fornita e restituisce la vista e l'ETag aggiornati. 428 senza header e 412 per versione obsoleta |
| `POST /receipts/{receiptId}/drafts/{draftId}/duplicate-decision` | Key, If-Match bozza, `{ decision, candidateReceiptId, reason, expectedCandidateDraftVersion? }`. 200, risultato persistito. `MergePages` richiede anche la versione della bozza candidata |
| `GET /jobs/{id}` | Stato funzionale, tentativo, receipt/bozza, data eventuale del tentativo successivo e codice errore sanitizzato |

`header` contiene `storeId`, `merchantName`, `merchantAddress`, `merchantVatNumber`, `receiptNumber`, `purchaseDate`, `purchaseTime`, `timeZone`, `currency` e `declaredTotal`, tutti facoltativi in bozza. `lines` è un array ordinato con `lineIdentityId` facoltativo per righe nuove, `description`, `kind`, `quantity`, `saleUnit`, `unitPrice`, `lineAmount`. `kind` è `Product`, `Service`, `Deposit`, `Return` o `Unknown`. Quantità, prezzi e importi sono stringhe decimali con punto, scale rispettivamente 6, 4 e 2. `duplicate` è null quando assente, altrimenti `{ pending, candidateReceiptIds, decision?, candidateReceiptId? }`.

## Persistenza e confini per T12–T17

- `personal.receipt_operations` lega actor/workspace, operazione e digest della key al digest del payload normalizzato e al risultato originale. La versione attesa e il target entrano nel digest delle operazioni versionate. Il replay avviene prima di rivalutare il target già mutato. Hash diverso dà 409 `idempotency_conflict`. Operazione concorrente con la stessa chiave dà 409 `idempotency_in_progress` e `Retry-After: 1`. La manutenzione storage rimuove i risultati dopo sette giorni.
- Staging, collegamento dei riferimenti immutabili, receipt, draft e job AI condividono il commit PostgreSQL. Il flusso usa `ReceiptProcessingQueue.AddAsync` per lo snapshot di configurazione e invoca il dispatcher dopo il commit. Con elaborazione disabilitata, la modalità Manual funziona e la modalità Ai restituisce 503 con rollback. Lo stage resta disponibile dopo un manifest non valido. Il job della prova usa lo stub M1 e porta la bozza a `NeedsReview`.
- `ReceiptFingerprint.For(draft)` serve anche T14. Corrispondenza per data, numero, valuta, totale e store verificato o nome+indirizzo normalizzati. Il matching visita solo pointer bozza/pubblicato nel workspace. `KeepBoth` registra la scelta e lascia la bozza. `DiscardDuplicate` annulla la bozza sorgente e svuota il working pointer. `MergePages` copia solo hash assenti nella bozza candidata, mantiene gli originali della sorgente e la annulla. Gli ultimi due percorsi operano su sorgenti mai pubblicate. Tutte le scelte registrano attore, destinazione, motivo, versione e fingerprint nell'audit immutabile.
- La riga manuale conserva `ReceiptLineIdentity` tra gli edit e punta a un `RawPrintedFragment` con `Origin=Manual`. I dati `ManualUnitPrice`, `ManualLineAmount` e `ManualDescription` rappresentano l'input esplicito. `PrintedUnitPrice`, `PrintedAmount` e `RawText` preservano le fonti stampate. Un edit delle linee invalida i componenti derivati della bozza. T15 calcola il ledger, T16 copia fingerprint ed evidenze nella revisione e T17 consuma le route sopra.

## Esiti

PostgreSQL 18.7 isolato, digest `sha256:64c8b0d31e4ab6ea665e8426ea406a94bf52de3c05b3a4a8bf713704eefa9328`, SDK Docker .NET 10.0.404. Fixture esclusivamente sintetiche.

| Comando o scenario | Exit | Risultato |
|---|---:|---|
| `dotnet restore tests/bBasket.Api.Tests/bBasket.Api.Tests.csproj --locked-mode` | 0 | Grafo NuGet esistente ripristinato |
| `dotnet test tests/bBasket.Api.Tests/bBasket.Api.Tests.csproj --no-restore` | 0 | Passed 16, Failed 0, Skipped 0. Sono inclusi tre test T13 con Identity, PostgreSQL e Quartz reali |
| `dotnet ef migrations has-pending-model-changes`, script idempotente T10→T13 e `psql -v ON_ERROR_STOP=1` ×2 | 0 | Nessun drift del modello, il marker preesistente è preservato e il trigger audit è installato una sola volta |
| Manuale e isolamento | 0 | Replay canonico e stesse intestazioni, 409 payload diverso o in corso e Retry-After, 404 A/B, ETag stale, fragment Manual, nessun job |
| Completamento e recovery | 0 | Manifest errato lascia staging aperto, foto Manual scaricabile soltanto nel workspace. Ai crea un solo job e conserva la risposta originale al replay. Rimosso il trigger su scheduler in standby, il riconciliatore lo ricrea e il job termina |
| Decisioni | 0 | KeepBoth, DiscardDuplicate, MergePages, audit immutabile, pagina identica esclusa dal merge e originali sorgente presenti |
| `docker build --tag bbasket-t13-backend:local .` | 0 | Build finale con Dockerfile canonico e restore locked |

[Test HTTP](../../tests/bBasket.Api.Tests/ReceiptIntakeTests.cs)
