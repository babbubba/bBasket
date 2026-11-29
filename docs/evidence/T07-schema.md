# T07 — Migrazione iniziale PostgreSQL

Baseline 3.4, M1 con eccezione fake/manuale autorizzata. La migrazione EF `20261129233257_InitialSchema` crea le tabelle globali `catalog` e private `personal` necessarie al primo verticale. Lo snapshot EF è nello stesso progetto Infrastructure. [Task T07](../execution/tasks/M1.md#t07) · [Contratti T04](T04-M0-contracts.md#3-erd-e-propriet%C3%A0-di-migrazione)

## Modello e vincoli

- `catalog` contiene insegne, negozi, prodotti e formati senza ownership workspace. La riga collega un formato solo al suo prodotto, il codice negozio verificato è unico per insegna e la validità del formato è un intervallo non vuoto.
- `personal` contiene Identity, workspace, membership e grant espliciti. `BasketDbContext` usa chiavi `Guid` e forma Identity standard per account pre-provisionati. Le tabelle del framework usano prefisso `asp_net_`. La migrazione crea la struttura e la fixture SQL inserisce due workspace e due principal sintetici in una transazione con rollback.
- Receipt ha pointer separati per bozza e revisione e token di concorrenza EF. Chiavi composite impediscono pointer, righe, evidenze e fonti di altri receipt o workspace. Un indice parziale limita le bozze attive a una per receipt. Nei figli si imposta `SnapshotId` e `IsPublished`. Il DB calcola `DraftId` e `RevisionId` in XOR e applica le due FK. Le scritture EF persistono il parent prima dei figli nello stesso confine transazionale. I trigger impediscono aggiornamenti a revisioni, loro figli e bozze terminali e impediscono di riportare un documento annullato a uno stato attivo.
- Lineage collega una riga della revisione precedente presente nello storico a una nuova riga del medesimo receipt. Il ledger lega eventi unici a frammenti con origine `Printed` o `Manual`, conserva pagamenti separati e impone un parent `Counted` nello stesso snapshot agli eventi già inclusi. L'estensione PostgreSQL `btree_gist` consente al vincolo di esclusione di impedire la sovrapposizione tra allocazioni conteggiate e tra allocazione e uso dell'intero frammento. T15 valida gli importi delle allocazioni e la quadratura del ledger prima di confermare. [PostgreSQL btree_gist](https://www.postgresql.org/docs/18/btree-gist.html)
- Quantità `numeric(18,6)`, unit price `numeric(18,4)`, importi fiscali `numeric(18,2)`, data/ora stampata locale distinte dai timestamp tecnici. Una revisione riconciliata richiede che totale dichiarato e dovuto coincidano. La fonte prezzo è privata, univoca per snapshot/riga/regola e referenzia la versione esatta della riga pubblicata e l'autorizzazione prezzo dello stesso workspace. `NULLS NOT DISTINCT` protegge l'unicità della decisione corrente quando non esiste scope specifico.
- Storage, scheduler, alias, tassonomia, nutrizione e osservazioni di mercato entrano nelle rispettive migrazioni additive. T27 estende il contratto della fonte privata con osservazione e vincolo di unicità della fonte pubblicata. La policy HTTP e i filtri di accesso appartengono a T08.

## Connessione e migrazione

La configurazione runtime è `ConnectionStrings:Basket`, variabile `ConnectionStrings__Basket`. La registrazione del contesto non apre una connessione all'avvio. T11 gestisce applicazione delle migrazioni, separazione delle credenziali e readiness del database configurato. La migrazione richiede un ruolo abilitato al DDL e a creare le estensioni `pg_trgm` e `btree_gist`. La cronologia EF è `public.__ef_migrations_history`.

```powershell
dotnet tool restore
dotnet ef database update --project src/backend/bBasket.Infrastructure --startup-project src/backend/bBasket.Api --context BasketDbContext
```

Eseguire il comando con SDK 10.0.404 e connessione già immessa nell'ambiente del processo. Nel runner di verifica, `psql -v ON_ERROR_STOP=1 -f t07-core-invariants.sql` usa esclusivamente il database predisposto per i test. [Fixture relazionale](../../tests/integration/database/t07-core-invariants.sql)

## Esiti

| Verifica | Exit | Risultato |
|---|---:|---|
| Restore SDK Docker e tool `dotnet-ef` | 0 | NuGet locked, EF/Identity/tool 10.0.15, Npgsql 10.0.4 |
| `dotnet ef database update` su PostgreSQL 18.7 effimero | 0 | Migrazione iniziale applicata. Ripetizione senza operazioni |
| `dotnet ef migrations has-pending-model-changes` | 0 | Modello coerente con lo snapshot |
| `dotnet ef migrations script --idempotent` con due applicazioni `psql -v ON_ERROR_STOP=1` | 0 | Una sola migrazione registrata su DB con schema preesistente. Record esterno intatto |
| `dotnet ef database update 0` e riapplicazione | 0 | Test su DB isolato. Tabelle T07 rimosse, storico svuotato, record esterno intatto. Riapplicazione riuscita |
| `psql -v ON_ERROR_STOP=1 -f t07-core-invariants.sql` | 0 | 21 rifiuti previsti e controlli positivi, inclusi A/B, tipi, ledger e lineage. Rollback fixture completato |
| Probe temporaneo `dotnet run --project /tmp/t07-probe/T07Smoke.csproj` | 0 | Creazione/verifica password Identity, parent generati e fonte tramite EF, aggiornamento con versione obsoleta rifiutato. Rollback fixture completato |
| `dotnet test tests/bBasket.Api.Tests/bBasket.Api.Tests.csproj --no-restore` | 0 | Passed 5, Failed 0, Skipped 0 |
| `docker build --tag bbasket-t07-backend:local .` e smoke HTTP immagine | 0 | Build T05 digest-pinned. `/api/v1/ready` e `/api/v1/health` 200 senza configurazione DB |
| `dotnet package list --project src/backend/bBasket.Api/bBasket.Api.csproj --include-transitive --vulnerable --no-restore` | 0 | NuGet.org senza advisory per il grafo verificato |

PostgreSQL 18.7 ha usato il digest M0 `sha256:64c8b0d31e4ab6ea665e8426ea406a94bf52de3c05b3a4a8bf713704eefa9328`, senza porte DB pubblicate. La verifica con Identity si è svolta tramite store EF e fixture sintetica. Le prove HTTP A/B reali per le route applicative sono T08, la conferma e le transazioni di dominio T15–T16.
