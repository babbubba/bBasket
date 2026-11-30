# T09 — Storage privato degli scontrini

M1 · R-04, R-12, R-14 · `codex/t09-storage` · base `b5b32e7`. [Handoff](../handoffs/20261130-T09-storage.md).

## Storage e API

Impostare `Storage__RootPath` al percorso assoluto di un volume dedicato e scrivibile dall'utente del runtime. Montare il volume solo nei processi autorizzati. Usare `bBasket.Api --sweep-storage` con accesso al medesimo volume e database per la manutenzione. Il comando è one-shot e stampa conteggi aggregati. Per backup/restore applicare la procedura documentata in T04 e verificare hash e riferimenti in G6.

| Metodo e percorso sotto `/api/v1` | Contratto |
|---|---|
| `POST /receipt-uploads` | JSON `{}` per una nuova ricevuta, oppure `receiptId`, `draftId` ed `expectedDraftVersion` insieme. Richiede `Idempotency-Key` e CSRF. Risponde `201`, `Location`, `ETag` e limiti. Replay con stesso target riproduce la risposta iniziale. |
| `GET /receipt-uploads/{id}` | Stato dello staging aperto, hash e metadati delle pagine, `ETag`. |
| `PUT /receipt-uploads/{id}/pages/{pageIndex}` | Un campo multipart `file`, indice da 0 a 9 e `If-Match` strong. Risponde `204` e `ETag`. Il retry dei byte identici mantiene la versione. |
| `DELETE /receipt-uploads/{id}` | Annulla staging aperto con `If-Match` e CSRF. |
| `GET /receipt-uploads/{id}/pages/{pageIndex}`, `GET /receipt-images/{id}` | Download originale autenticato, senza URL pubblico, attachment e `private, no-store`. Staging limitato al principal e workspace, allegati al workspace. |

Firma validata con JPEG/PNG/WebP. Massimi 10 pagine, 15 MiB e 40 MP per immagine, 100 MiB e 160 MP per staging. L'originale mantiene byte, EXIF e SHA-256. Il derivato JPEG orientato e ridimensionato a un lato massimo di 2.400 px rimuove i metadati dell'originale. Sono persistiti dimensioni originali, orientamento EXIF, dimensioni e checksum del derivato. Crop/tiling specifici del provider seguono in T14.

Il volume usa esclusivamente chiavi GUID generate dal servizio. I file temporanei sono pubblicati con rename senza overwrite dopo la validazione. Staging inattivo 24 h, chiavi orfane dopo 48 h e metadati terminali dopo 7 giorni. La rimozione dei riferimenti scaduti è committata prima del controllo e della rimozione dei file. La manutenzione riconvalida i riferimenti con il lock PostgreSQL esclusivo condiviso come protocollo con append e attach. Derivati e originali ancora referenziati sono trattenuti. Le immagini allegate conservano gli originali di draft/revisioni/void, con cancellazione esplicita autorizzata come da policy T04.

T13 compone `LockOpenUploadAsync` e `AttachAsync` nello stesso commit che crea/aggiorna receipt e draft e registra il processing job. La seam verifica versione e manifest ordinato degli hash, inserisce riferimenti permanenti e chiude lo staging. L'endpoint `/complete` e il job appartengono a T13.

## Verifiche osservate

| Comando / controllo | Exit | Risultato |
|---|---:|---|
| `dotnet ef migrations add T09ReceiptStorage --project src/backend/bBasket.Infrastructure --startup-project src/backend/bBasket.Api --output-dir Persistence/Migrations` | 0 | Migrazione additiva `20261130001329_T09ReceiptStorage` e snapshot. |
| `dotnet test tests/bBasket.Api.Tests/bBasket.Api.Tests.csproj` nel container SDK `10.0.404` con PostgreSQL 18.7 effimero | 0 | 13/13. PostgreSQL reale, HTTP A/B, CSRF, precondizioni, limiti byte/pixel, firma/MIME, symlink, retry, originale immutato, scrubbing/rotazione EXIF, attach concorrente al GC e recupero orfani. Verifica finale eseguita dal coordinatore. |
| `docker build --file Dockerfile --tag bbasket-api:t09 .` | 0 | Restore locked e publish Release. Manifest locale `sha256:894fe0b1889234ef7b3e064929f9fddde50d00df392146c7a5323ecbbb3692aa`. |
| `docker build --tag bbasket-t09-native:probe .` in contesto temporaneo e `docker run --rm --network none bbasket-t09-native:probe` | 0 | Generazione e decode JPEG sintetico 48×24 nel runtime pubblicato, con assembly SkiaSharp, runtimeconfig e deps dell'API pubblicata, senza altre librerie aggiunte all'immagine. |

SkiaSharp e `SkiaSharp.NativeAssets.Linux.NoDependencies` sono a 4.158.0. La variante Linux standard ha fallito per `libfontconfig` assente nell'immagine SDK. La variante ufficiale senza dipendenze fontconfig mantiene API, versione e licenza MIT. Il primo test isolato senza rete non poteva fare restore NuGet. La prima prova DB con fixture separate ha mostrato DDL concorrente. Restore sulla rete Docker isolata e fixture PostgreSQL condivisa hanno consentito la prova finale. [SkiaSharp](https://www.nuget.org/packages/SkiaSharp/4.158.0), [asset Linux NoDependencies](https://www.nuget.org/packages/SkiaSharp.NativeAssets.Linux.NoDependencies/4.158.0).
