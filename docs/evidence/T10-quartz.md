# T10 — Scheduler persistente e fence di esecuzione

M1, requisiti R-04/R-12. Base integrata `50c3e09` con T09. Scheduler Quartz.NET 4.8.1 su PostgreSQL 18.7 e stato applicativo in `processing.jobs`. La migrazione `20261130065510_T10ReceiptProcessing` aggiunge sia lo stato applicativo sia lo schema dello scheduler, dopo `20261130001329_T09ReceiptStorage`. [Task T10](../execution/tasks/M1.md#t10) · [Contratto T04](T04-M0-contracts.md#7-quartz-retry-e-recovery)

## Contratto di esecuzione

- In deployment T11, applicare le migrazioni come ruolo DDL prima di avviare l'unica istanza con `Processing__Enabled=true`. Il backend usa `ConnectionStrings__Basket` per EF e AdoJobStore. Con processing abilitato, readiness richiede uno scheduler in esecuzione. Lo store Quartz verifica lo schema prima di partire. Pool da un thread e clustering disabilitato.
- Il servizio `ReceiptProcessingQueue.Add` registra il job contro workspace, attore, receipt, bozza e versione. Il chiamante persiste bozza e record nello stesso commit e invoca `DispatchAfterCommitAsync` dopo il commit. Il riconciliatore Quartz eseguito all'avvio e ogni minuto ripara il gap di scheduling. Chiavi deterministiche legano le firing a job, tentativo e dispatch generation. La riconciliazione termina un Running orfano con nuovo fence solo se lo scheduler non rileva trigger o firing.
- `ProcessingJobStore` prende lock su autorizzazione, receipt, draft e job in transazioni brevi. Fissa e rivalida bozza corrente, versione, stato, membership attiva e generation. Il limite è 8 prenotazioni durabili prima delle chiamate e una deadline di 10 minuti dal primo avvio. La recovery Quartz mantiene tentativo e consumi e incrementa execution generation. Il retry funzionale arriva a tre tentativi complessivi con 10 s e 60 s di backoff e Retry-After entro deadline.
- Lo stub M1 sposta una bozza valida a `NeedsReview` nella stessa transazione del checkpoint finale. Un risultato tardivo non modifica una bozza annullata, void o superata. Cancel committa lo stato prima dell'interruzione cooperativa. Le invocazioni esterne restano fuori dalla transazione. T12 sostituisce lo stage, T13 usa il confine di enqueue e T16 conserva il lock order per void/conferma.

[Quartz AdoJobStore](https://www.quartz-scheduler.net/documentation/quartz-4.x/tutorial/job-stores.html) · [DDL e licenza](../../src/backend/bBasket.Infrastructure/Processing/Sql/NOTICE.md)

## Provenienza DDL

DDL upstream v4.8.1, commit `10bf35e7409cab54bdcad05a8cf7732d47e5ab5f`, SHA-256 upstream `2CFD61FD706512A310A1CD3758B2F029602D4551A2D64C78EE5A8FB45426CEB8`. L'unica modifica è `DropDb=0`, SHA-256 LF `E320E2450288E8F8252CC0557416E93115C76993842FE1B5BCF3A24391ADEBCA`. L'installazione EF usa search path locale `quartz, pg_catalog`. Il risultato contiene 15 tabelle Quartz e nessuna tabella Quartz in public. Il rollback T10 rimuove le proprie tabelle nella verifica isolata, mentre il backup di deployment mantiene insieme stato applicativo e schema Quartz.

## Prove

PostgreSQL 18.7 digest `sha256:64c8b0d31e4ab6ea665e8426ea406a94bf52de3c05b3a4a8bf713704eefa9328`, .NET SDK 10.0.404, runtime 10.0.15. Rete Docker dedicata e database effimeri, senza porte DB pubblicate. Lo stage del [probe](../../tests/integration/bBasket.Processing.Probe/Program.cs) è sintetico, le transazioni, trigger, retry e recovery sono reali.

| Comando / prova | Exit | Risultato |
|---|---:|---|
| `dotnet ef database update` sul DB nuovo | 0 | Applicate le tre migrazioni. Rilevate 15 tabelle Quartz e `processing.jobs` |
| `dotnet ef migrations has-pending-model-changes --no-build` | 0 | Snapshot coerente dopo l'integrazione di T09 |
| `dotnet ef migrations script T09ReceiptStorage T10ReceiptProcessing --idempotent`, `psql -v ON_ERROR_STOP=1` ×2, downgrade isolato a T09 e upgrade | 0 | Unica installazione, 15 tabelle in quartz. Il marker preesistente resta intatto dopo replay e downgrade |
| `dotnet …/bBasket.Processing.Probe.dll exercise` | 0 | Startup recupera job committato senza trigger e ferma orfano senza firing. Replay con singolo commit |
| Stesso probe, retry e budget | 0 | Tre tentativi con ritardi reali 10 s e 60 s, tre prenotazioni per transitori. Ottava prenotazione valida, nona rifiutata |
| Stesso probe, cancel e void durante stage | 0 | Il risultato dopo cancel non modifica lo stato o la versione; dopo void la bozza resta invariata |
| Probe `seed-crash`, `crash <id>`, `docker kill --signal KILL <container>`, `recover <id>` | 0 / 137 / 0 | Arresto effettivo del primo worker dopo la prima prenotazione. Secondo worker usa generation 2, respinge la 1, conserva il budget e aggiorna la bozza una volta |
| `docker build --tag bbasket-t10-backend:local .` | 0 | Dockerfile canonico con restore locked e publish |
| `pg_dump --format custom`, `pg_restore --no-owner --exit-on-error`, avvio dell'immagine finale e `GET /api/v1/ready` | 0 | Dump a worker fermo. Immagine pronta con protezione Identity sintetica, job pendente ripreso da PostgreSQL ripristinato con stato Succeeded e generation 1 |
| `dotnet test tests/bBasket.Api.Tests/bBasket.Api.Tests.csproj --no-build --no-restore` con DB effimero | 0 | Passed 13, Failed 0, Skipped 0 |
| `dotnet package list --project src/backend/bBasket.Api/bBasket.Api.csproj --include-transitive --vulnerable --no-restore` | 0 | NuGet.org senza advisory per il grafo verificato |

Per ripetere il probe, applicare le migrazioni a PostgreSQL effimero, impostare `BBASKET_T10_TEST_CONNECTION` e compilare `tests/integration/bBasket.Processing.Probe/bBasket.Processing.Probe.csproj`. Per la prova crash, usare processi separati sul medesimo DB. Terminare forzatamente solo il processo di test dopo `READY_FOR_PROCESS_KILL` e attendere l'exit 137 prima di avviare il recovery. Il runtime minimale ha emesso un avviso sul supporto GSS opzionale nel primo probe. Connessione e recovery sono riusciti. Il primo smoke dell'immagine con Identity priva di configurazione ha restituito 503 su readiness. La ripetizione con certificato sintetico effimero e protezione Identity configurata ha restituito 200 sul DB iniziale e ripristinato.
