# T15 — Ledger deterministico

Il componente `ReceiptLedger.Evaluate` riceve le collezioni di una sola bozza o revisione. Gli ID dei frammenti, delle righe e del parent devono risolversi in quello snapshot. Chi carica i dati applica lo scope di ricevuta e workspace. Il valutatore usa gli importi fiscali dei componenti e restituisce dovuto, differenza firmata (`computato − dichiarato`), somma applicata dei pagamenti, importi per riga e codici di review.

- `Counted` somma un evento e una fonte primaria una sola volta. Se una fonte è divisa in allocazioni, ciascuna ha un indice distinto e la somma deve coincidere con il totale della fonte verificato separatamente. Le evidenze aggiuntive restano ordinate nell'input, appartengono allo snapshot e sono distinte dalla fonte primaria e tra loro.
- `IncludedInOther` conserva il riferimento al parent conteggiato e il motivo. Uno sconto documento privo di attribuzione incide solo sul dovuto. Voci di pagamento e riepilogo restano fuori dal ledger.
- Quantità e prezzo sono decimali. L'estensione calcolata è arrotondata al centesimo, a metà lontano da zero. Il controllo confronta l'estensione e l'importo fiscale della riga e riconosce gli importi con inclusione documentata. Importi mancanti restano null. Cauzione negativa, reso, sconto e arrotondamento conservano il segno esplicito.
- Con pagamenti dichiarati completi, la somma applicata è confrontata con il dovuto dichiarato. Quando contanti e resto sono entrambi disponibili, la loro differenza si confronta con l'applicato. I due controlli mantengono l'applicato separato dal totale fiscale.
- Uno scostamento esatto di un centesimo richiede review. `NeedsReview` distingue problemi per cui è possibile una conferma con eccezione da prerequisiti obbligatori. `Invalid` segnala un ledger o dati numerici da correggere. T16 verifica il grant e il motivo, congela lo snapshot e pubblica un'eccezione autorizzata come `Discrepancy`.

## Prove

Fixture esclusivamente sintetiche, ispirate al manifest [T04](T04-fixtures.json). SDK .NET Docker 10.0.404 con digest CI `sha256:8c6edfb26c85153f236d26efebd9ad349aec403583f343f201ee67838b23658d`.

| Comando | Exit | Esito |
|---|---:|---|
| `dotnet test tests/bBasket.Api.Tests/bBasket.Api.Tests.csproj --configuration Release --filter FullyQualifiedName~ReceiptLedgerTests -p:RestoreLockedMode=true` | 0 | 16 passati |
| `dotnet test tests/bBasket.Api.Tests/bBasket.Api.Tests.csproj --configuration Release --no-restore` | 0 | 32 passati, 0 falliti, 0 saltati con PostgreSQL 18.7 effimero (digest `sha256:64c8b0d31e4ab6ea665e8426ea406a94bf52de3c05b3a4a8bf713704eefa9328`) |

Le prove coprono sconti conteggiati e inclusi, coupon di documento, ticket più carta, contanti e resto, reso, peso e rounding esplicito, centesimo di differenza, copertura incompleta, campi mancanti, evidenze duplicate/fuori scope, allocazioni e limiti numerici. [Test](../../tests/bBasket.Api.Tests/ReceiptLedgerTests.cs)
