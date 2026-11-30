# T02 — Spike vision Sparky

2026-11-29 17:34 UTC. Base `d8cdcce`, branch `codex/m0-preflight`. Windows x64, .NET SDK `10.0.403`, runtime `10.0.14`, due fixture sintetiche generate in memoria. Prova ripetibile con il [probe isolato](T02-vision-probe.cs). Revisione del coordinatore richiesta.

**Aggiornamento 30 novembre.** Discovery autenticata HTTP 200 e ID del modello selezionato presente. L'inferenza reale con schema strict ha riconosciuto 4/4 frammenti e il totale esatto su entrambi i layout sintetici. Vision roundtrip 46,659 s e 28,067 s, tempo totale 75,193 s, exit 0. L'API nel container Compose ha completato discovery e salvato il modello selezionato per tutti e quattro gli specialisti in un database effimero. L'endpoint e la chiave restano nel profilo locale escluso da Git. La misura dei riquadri sulla foto reale è registrata a parte. [Report bounding box](20261130-T02-T18-bbox.md).

## Configurazione verificata nella sessione iniziale

| Controllo | Esito |
|---|---|
| Nomi delle variabili d'ambiente del processo, file di progetto inclusi quelli locali, cronologia Git di progetto | Nessuna configurazione Sparky utilizzabile. |
| File hosts di Windows, alias SSH e record SSH in chiaro con riferimento a Sparky, directory di configurazione con nome pertinente | Nessun riferimento Sparky utilizzabile. |
| `dotnet run --file docs/evidence/T02-vision-probe.cs -- --live` | Exit `2`, configurazione assente. Uscita prima della connessione. |

I controlli locali hanno emesso solo nomi generici di file, booleani o esiti sanitizzati. Nessun servizio Sparky è stato contattato o modificato. L'ID effettivo, la build del server, il projector, il contesto, la quantizzazione e la disponibilità vision restano da verificare. Il [model card Qwen3.5-35B-A3B](https://huggingface.co/Qwen/Qwen3.5-35B-A3B) dichiara multimodalità e Apache-2.0 per il modello upstream. Il modello e l'eventuale derivato quantizzato installati su Sparky richiedono verifica separata.

## Prova ripetibile e risultati

I comandi seguenti si eseguono dalla radice del worktree con `dotnet run --file docs/evidence/T02-vision-probe.cs -- <modalità>`. Il probe usa `OpenAI 2.15.0`, `Microsoft.Extensions.AI.OpenAI 10.11.1`, `JsonSchema.Net 9.7.0` e `SkiaSharp 4.158.0`. Nel test fake un handler in-process osserva i messaggi serializzati in uscita e risponde con valori prefissati. I test negativi hanno exit `1` quando il probe rifiuta la risposta come previsto.

Il primo avvio con configurazione AOT implicita ha prodotto avvisi di reflection e `InvalidOperationException` in discovery fake. L'eseguibile isolato usa JIT e la ripetizione ha superato discovery e round trip. `dotnet --info` ha restituito SDK, runtime e RID con exit `1` per un'eccezione nell'inventario workload MSI. La build e l'esecuzione del probe sono riuscite. I metadati della cache locale attribuiscono i quattro pacchetti diretti a nuget.org.

| Modalità | Exit | Atteso e osservato |
|---|---:|---|
| `--fake` | 0 | `GET /v1/models` trova l'ID selezionato. `POST /v1/chat/completions` contiene testo, `image_url` con data URL PNG decodificabile, `json_schema` e `strict=true`. Entrambi i layout producono `finish_reason=stop`, identità del modello corrispondente, JSON conforme, frammenti 4/4, totale ed evidenza del totale esatti. |
| `--fake-truncated` | 1 | Rifiuto su entrambi i layout con `finish_reason=length`, pur con JSON e campi altrimenti validi. |
| `--fake-invalid` | 1 | Rifiuto su entrambi i layout di JSON `{}` con `finish_reason=stop`. |
| `--fake-model-mismatch` | 1 | Rifiuto su entrambi i layout per identità inattesa nella risposta, con JSON altrimenti valido. |
| `--live` | 2 | Preflight locale bloccato. Discovery, inferenza, verifica del server e timing live `NOT RUN`. |

| Fixture sintetica | Frammenti | Round trip fake / totale fixture fake | SHA-256 PNG |
|---|---:|---:|---|
| Layout 1, monocolonna abbreviata | 4/4 | 128 ms / 210 ms | `bb8e1c8df7bd6b0be8c09501ecebcfa1ecf01bd6097041f5b1503509fa78f0da` |
| Layout 2, importi allineati a destra | 4/4 | 2 ms / 13 ms | `311c1406c0d8f3bf4035de1864f28c6fc6cfb76d191ceae497e57a2b0b54f32a` |

Totale fake 328 ms. Queste durate misurano il percorso locale e non stimano la latenza Sparky. Il probe misura il round trip della chiamata multimodale e il totale per fixture, che include rendering e validazione. Il tempo GPU interno resta da verificare dove il server espone la metrica. I valori del fake sono prefissati. La copertura 4/4 prova il percorso di controllo, mentre la qualità di trascrizione va misurata sul modello reale. Lo schema ridotto verifica frammenti, totale ed evidenza, le cui comparazioni tollerano differenze nella spaziatura degli allineamenti e preservano il raw. Lo schema di produzione è responsabilità di T12. Tool calling, tiling, OCR e asset nativi Linux sono fuori dal percorso verificato in questa prova.

### Dipendenze

| Pacchetto | Evidenza di compatibilità e licenza |
|---|---|
| `OpenAI 2.15.0` | Build ed esecuzione .NET 10. MIT. [NuGet](https://www.nuget.org/packages/OpenAI/2.15.0) |
| `Microsoft.Extensions.AI.OpenAI 10.11.1` | Linea 10.x con target `net10.0`, astrazioni `10.11.1`, dipendenza SDK `OpenAI >= 2.14.0`. Eseguito via `ChatClient.AsIChatClient()`. MIT. [NuGet](https://www.nuget.org/packages/Microsoft.Extensions.AI.OpenAI/10.11.1) |
| `JsonSchema.Net 9.7.0` | Validazione Draft 2020-12 sullo smoke. Sorgente MIT. La pagina di licenza del binario NuGet descrive un accordo di manutenzione applicabile ad attività che generano ricavi per utenti con ricavi lordi annui di almeno 10.000 USD, con le esenzioni indicate. Il test è sperimentale privato. T12 dovrà verificare la distribuzione scelta e l'applicabilità se cambia l'uso. [Licenza del pacchetto](https://www.nuget.org/packages/JsonSchema.Net/9.7.0/License) |
| `SkiaSharp 4.158.0` | Rendering/decodifica PNG Windows osservati. MIT. Asset Linux `4.158.0` disponibili, compatibilità effettiva da provare in T09. [Pacchetto base](https://www.nuget.org/packages/SkiaSharp/4.158.0), [asset Linux](https://www.nuget.org/packages/SkiaSharp.NativeAssets.Linux/4.158.0) |

## Ripresa del test live

1. Fornire al processo locale `BBASKET_SPARKY_BASE_URL` per l'endpoint OpenAI-compatible autorizzato terminante in `/v1`, `BBASKET_SPARKY_MODEL` con modello vision pubblicato e `BBASKET_SPARKY_API_KEY` se richiesto. Usare `BBASKET_SPARKY_NO_AUTH=1` per una configurazione esistente esplicitamente senza chiave. Per HTTP non loopback su un canale privato già autorizzato usare `BBASKET_SPARKY_PRIVATE_HTTP=1`. Valori in configurazione privata o variabili di processo, fuori da Git e dalle evidenze.
2. Eseguire `dotnet run --file docs/evidence/T02-vision-probe.cs -- --live`. Il probe fa discovery, poi invia due immagini sintetiche in sequenza al modello configurato. Timeout provvisori di 10 s per discovery e 90 s per richiesta, limite di 1.536 token di output, zero retry SDK. Se il server dichiara incompatibilità col formato `json_schema`, ripetere esplicitamente con `--live-json` e documentare la capability. Il validator locale resta attivo. Un ID risposta assente o differente lascia il risultato non accettato e richiede metadati verificabili sul modello.
3. Controllare frammenti ed evidenza nel raw e verificare i metadati effettivi del server in sola lettura. Il probe salva gli input sintetici e il testo raw in una sottodirectory temporanea dell'utente fuori da Git. Registrare nel report solo informazioni sanitizzate, hash, provenienza del modello, exit code e misure. Il probe stampa il nome della cartella temporanea per ritrovare l'artefatto. In HTTPS il client usa la verifica dei certificati di sistema e rifiuta redirect.

Serve la configurazione privata del servizio attivo per eseguire il passo 2. Il test usa fixture sintetiche incorporate, quindi non richiede una foto reale.
