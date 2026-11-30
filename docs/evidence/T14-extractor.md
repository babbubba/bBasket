# T14 — Estrazione scontrino ed evidenza della bozza

Verifica del 30 novembre 2026 su `codex/t14-extractor`, base `3221b5d`. SDK .NET 10.0.404, EF 10.0.15, PostgreSQL 18.7 in rete Docker isolata e SkiaSharp 4.158.0. Contratto ReceiptExtractor v1 validato dall’harness T12 con provider fake e risposte sintetiche, senza dati reali. Pin invariati OpenAI 2.15.0, Microsoft.Extensions.AI.OpenAI 10.11.1 e JsonSchema.Net 9.7.0. Revisione del coordinatore richiesta nell’handoff. [Handoff T14](../handoffs/20261130-T14-extractor.md)

## Risultati

| Prova | Caso atteso e osservato | Esito |
|---|---|---|
| Due layout con lo stesso contratto | JPEG compatto con nove frammenti. Tre frammenti conservano abbreviazione, quantità e importo della stessa riga. Dati stampati corroborano data e totale. Lo sconto e il pagamento restano distinti. Due workspace reali tramite Identity, owner 200 e altro workspace 404. Nessun prodotto, formato o negozio assegnato. | PASS |
| Copertura e sovrapposizione | JPEG verticale 220 × 2100. Tre segmenti con altezze 1024, 1024 e 308. Lo stesso scontrino sintetico ripete una riga nella fascia sovrapposta e ha un’altra riga identica in una posizione diversa. Restano due righe contate. Il fondo illeggibile resta incompleto. Il candidato 42,00 privo di riscontro stampato resta Unknown, con importo nullo. | PASS |
| Retry e checkpoint | Il secondo segmento fallisce una volta con errore transitorio. Sul retry, il primo segmento viene letto dal checkpoint. L’esecuzione termina con tre checkpoint e quattro chiamate conteggiate. | PASS |
| Output inutilizzabili | JSON scorretto, codice Truncated con JSON altrimenti valido e carattere nullo incompatibile con PostgreSQL producono job Failed, bozza NeedsReview, copertura incompleta e zero frammenti inventati. | PASS |
| Fencing | La risposta fake arriva dopo l’incremento della versione della bozza. Il job termina Cancelled, senza checkpoint, riepilogo o frammenti. | PASS |
| Sparky e ricevuta reale | Nessun endpoint e modello Sparky con G0b verificato disponibile nell’ambiente. Il sample è sintetico, quindi non misura leggibilità, accuratezza, throughput o limiti live. T18 riprende il live smoke dopo G0b. | NOT RUN |

## Comandi

| Comando | Exit code | Esito |
|---|---:|---|
| `dotnet ef migrations add T14ReceiptExtraction --project src/backend/bBasket.Infrastructure --startup-project src/backend/bBasket.Api --output-dir Persistence/Migrations --no-build` | 0 | Migrazione additiva `20261130121000_T14ReceiptExtraction` con riepilogo privato, checkpoint e FK composite di scope. |
| `dotnet restore tests/bBasket.Api.Tests/bBasket.Api.Tests.csproj --locked-mode --source https://api.nuget.org/v3/index.json` e `dotnet tool restore` | 0 | Lock esistenti riutilizzati. |
| `dotnet ef migrations has-pending-model-changes --project src/backend/bBasket.Infrastructure --startup-project src/backend/bBasket.Api` | 0 | Nessuna differenza rispetto allo snapshot. |
| `dotnet test tests/bBasket.Api.Tests/bBasket.Api.Tests.csproj --no-restore` con `BBASKET_TEST_POSTGRES` effimero | 1 intermedio, 0 finale | Primo giro 32/33, corretta una query EF del test. Secondo 33/33. Con la prova retry, 33/34 per saturazione del limite login condiviso di TestServer. Il fixture assegna un indirizzo sintetico a ogni browser e conserva il test esplicito del limite. Giro finale 34/34. |
| `docker build --file Dockerfile --tag bbasket-api:t14 .` | 0 | Immagine Release Linux con manifest `sha256:418edae4788eb390eac1a3206211d74377bd9683aff68665512a5c1408562293`. |
| `docker run --rm --network none --entrypoint sh bbasket-api:t14 -c 'id -u && ldd /app/runtimes/linux-x64/native/libSkiaSharp.so && test -w /app/receipt-storage'` | 0 | UID 1654, librerie native risolte e directory storage scrivibile. Il crop JPEG viene eseguito nella suite. |
| `python scripts/check-plan.py` e `git diff --check` | 0 | 36 task, grafo aciclico, 14 requisiti bidirezionali, 8 gate, diff senza errori di whitespace. |

Le fixture e i nomi dei test sono in [ReceiptExtractionTests.cs](../../tests/bBasket.Api.Tests/ReceiptExtractionTests.cs). I JPEG vengono generati durante il test e non sono archiviati.
