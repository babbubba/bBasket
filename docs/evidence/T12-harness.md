# T12 — Harness AI specialistico

M2 · R-03, R-11, R-12 · `codex/t12-harness`, base iniziale `1dab237`. [Handoff](../handoffs/20261130-T12-harness.md) · [T02](T02-vision.md) · [T04](T04-M0-contracts.md).

## Contratti e consumo

| Specialista | Prompt e schema v1 | Modalità |
|---|---|---|
| `ReceiptExtractor` | `receipt-extract-v1` | Vision, frammenti raw, raggruppamenti, evidenza, copertura, pagamenti e rettifiche. |
| `ProductResolver` | `product-resolve-v1` | Testo, candidati e correlazioni limitati al set autorizzato dal caller. |
| `MerchandiseClassifier` | `merchandise-classify-v1` | Testo, proposta merceologica e controllo degli ID forniti. |
| `NutritionExtractor` | `nutrition-extract-v1` | Vision, basi dichiarate separate e qualificatori per valore o limite. |

I JSON Schema Draft 2020-12 sono risorse incorporate con riferimenti locali. La stessa versione identifica prompt, schema e limiti. Il harness rifiuta JSON malformato, proprietà duplicate, violazioni schema, riferimenti catalogo fuori whitelist e output oltre il limite. Il mapping usa System.Text.Json dopo la validazione JsonSchema.Net. Valori monetari e quantità usano stringhe decimali invarianti. Un output schema-valido con importi incoerenti resta materiale per la review e il riconciliatore T14/T15. Le prove sintetiche mantengono il totale `1.00` e la riga `8.00` distinti.

`ReceiptProcessingQueue.AddAsync` cattura la versione corrente della configurazione nel job. `AiHarness.RunForJobAsync` usa il pin originale, riserva il budget persistente T10 prima di invocare il provider, rispetta il deadline e restituisce un errore tipizzato con `Transient` e `RetryAfter` quando disponibili. Quartz conserva l'unica politica di retry. T14 usa i derivati T09 e mappa lo schema v1 in frammenti/evidenza della bozza; nessun output AI conferma un ledger o modifica catalogo. Le funzioni e i tool sono disabilitati. Fake genera DTO vuoti esplicitamente incompleti per la review manuale. La telemetria registra esito, durate provider/totale, byte e token se disponibili. Raw, prompt, immagini e ID privati non sono scritti su log o storage dall'harness.

## Configurazione

`Ai__Mode=Fake` è il default M2. L'attivazione esplicita di `Sparky` richiede `Ai__Sparky__BaseUrl` privata con suffisso `/v1` e `Ai__Sparky__ApiKey`, oppure `Ai__Sparky__NoAuth=true` per un servizio già autorizzato senza chiave. Lasciare `Ai__Sparky__AllowPrivateHttp` disattivato salvo un canale HTTP privato già autorizzato. Il client verifica i certificati, accetta connessioni solo a indirizzi privati, non usa proxy o redirect. Le impostazioni provengono da configurazione locale protetta.

Le voci `Ai__Sparky__Models__<indice>__Alias`, `Id`, `Specialists__<indice>`, `VisionVerified` e `StructuredOutput` definiscono l'allowlist server. `Alias` è il nome sanitizzato del modello. `Id` è l'ID esatto esposto dal provider. `VisionVerified` si abilita dopo la prova autorizzata. `StructuredOutput` è vero per default. La selezione interseca l'allowlist con `GET /v1/models`. Un modello sparito o modificato fallisce con il pin originario e può essere sostituito con un reprocess esplicito; nessun passaggio automatico a fake o cloud.

`GET /api/v1/admin/ai/models` elenca opzioni disponibili e capability sanitizzate. `GET /api/v1/admin/ai/specialists` restituisce le selezioni con `ETag`. `PUT /api/v1/admin/ai/specialists/{specialist}` accetta `{"model":"<alias>"}`, `If-Match` e CSRF. Richiesto `AiConfigurationAdmin` per tutte le route. La modifica produce una revisione immutabile delle quattro selezioni con attore e timestamp. Il pin dei job esistenti resta stabile. Fake ammette il modello testuale solo per resolver e classifier.

## Dipendenze

Pin OpenAI `2.15.0` e bridge Microsoft.Extensions.AI.OpenAI `10.11.1`, MIT, e JsonSchema.Net `9.7.0` con sorgente MIT. Il binario NuGet di JsonSchema.Net ha condizioni di manutenzione per specifici usi a ricavi, registrate in T02 e applicabili secondo il caso d'uso. [OpenAI](https://www.nuget.org/packages/OpenAI/2.15.0) · [Bridge](https://www.nuget.org/packages/Microsoft.Extensions.AI.OpenAI/10.11.1) · [Licenza binaria JsonSchema.Net](https://www.nuget.org/packages/JsonSchema.Net/9.7.0/License).

## Esiti

| Comando / prova | Exit | Esito |
|---|---:|---|
| `dotnet restore` di API test e probe T10, SDK 10.0.404 | 0 | Lockfile aggiornati con i pin T12. |
| `dotnet test tests/bBasket.Api.Tests/bBasket.Api.Tests.csproj --no-restore`, SDK Docker senza rete/DB | 0 | 19 passati, 8 integrazioni saltate. Trasporto HTTP sintetico OpenAI SDK/MEAI, fake e replay. |
| `dotnet ef migrations add T12ScratchAiConfiguration` e test API, copia temporanea a sola lettura dal worktree, PostgreSQL 18.7 effimero | 0 | 27/27, zero skip. Route e grant admin, CSRF, rifiuto vision incompatibile e versione stale, pin job originale, prenotazione T10 persistita e budget esaurito. Migrazione del laboratorio scartata con il container. |
| `dotnet ef migrations add T12AiConfiguration` sopra dev `ebd0633` | 0 | Migrazione additiva `20261130115730_T12AiConfiguration`, successiva a T13. |
| `dotnet ef migrations has-pending-model-changes` e `dotnet test tests/bBasket.Api.Tests/bBasket.Api.Tests.csproj --no-restore`, PostgreSQL 18.7 effimero | 0 | Nessun delta non migrato. 30/30, zero skip, inclusi i flussi T13 con il pin T12. |
| `docker build --file Dockerfile --tag bbasket-api:t12 .` | 0 | Restore locked e publish Release con T13 e migrazione T12. Manifest locale `sha256:ed99a11a860512168d69b663a328a2d65c7719c621b412a69e1554e50edd3418`. |
| `python scripts/check-plan.py` e `git diff --check` | 0 | Verifiche statiche. |

Il servizio live Sparky resta non configurato. Compatibilità di modello, projector, JSON constrained e latenza hardware rimangono da eseguire per G0b/T18.
