# Handoff codex / T18 / coordinator

- Checkpoint UTC: 2026-11-30 20:07. Chiusura 20:19 UTC.
- Branch/worktree: `codex/t18-live` (`bBasket-t18`), HEAD iniziale `8efedbc`. Modifiche locali in corso.
- Task: T18, R-02/R-04/R-08/R-11/R-12, G2. T18 e G2 BLOCKED dopo due prove live. Lock rilasciati.
- Deleghe: `t18_wire` (gpt-6.2-sol, medium), contratto vision, mapper, probe e test mirati. `t18_verify` (gpt-6.2-sol, low), smoke e prova live. Modelli richiesti ai tool; metriche di consumo non disponibili.
- Lock coordinatore: TASKBOARD, LATEST, questo handoff, diagnostica in `AiHarness.cs`.

## Stato e ordine di lavoro

`dev` e il remoto sono a `513d186`; T17 è integrato. G0a, G0b e G1 sono PASS. La prova T18 precedente ha validato una risposta su otto, con 3 righe su 22, e si è fermata prima della conferma. Vedere [handoff precedente](20261130-T18-live-coordinator.md) e [prova precedente](../evidence/T18-live-pwa.md).

1. Alleggerire la singola risposta vision secondo l'opzione B, preservare la semantica dei receipt e verificare la diagnostica sanitizzata. I log della validazione riportano keyword e percorso dello schema.
2. Eseguire i test .NET con PostgreSQL isolato, poi la prova PWA live con foto annotata già autorizzata. Verificare anche ledger, revisione, storico, duplicato e retry/idempotenza.
3. Valutare G2 sulle evidenze di T18. T19 e T20 (M3) dipendono da G2. La proposta a due chiamate per segmento richiede la decisione documentata nell'handoff precedente.

## Test ed evidenze

| Comando | Exit | Esito |
|---|---:|---|
| `git ls-remote --heads origin` | 0 | main remoto `78b055a`, dev remoto `513d186`, T18 remoto `8efedbc`. |
| `git diff --check dev...HEAD` | 0 | Diff ereditato senza errori whitespace. |
| `dotnet --list-sdks` | 0 | Host 10.0.403; pin repo 10.0.404. Usare percorso assoluto da directory esterna se necessario. |
| `docker run` con immagine PostgreSQL di CI e `docker inspect` | 0 | DB temporaneo `bbasket-t18-codex-test` sano su loopback, porta dinamica. Pulizia a carico del coordinatore. |
| `gh run list --branch dev --limit 2` | 0 | Ultima CI di `513d186` completata con successo. |
| `dotnet restore <progetto test> --locked-mode --source https://api.nuget.org/v3/index.json`, poi `dotnet test <progetto test> --no-restore` su `dev` | 0 | 54 passati, 0 falliti, 0 ignorati. .NET 10.0.403, VSTest/xUnit, PostgreSQL 18.7 isolato. |
| T18: `dotnet test` con filtro AiHarness, AiConfiguration e ReceiptExtraction | 0 | 33 passati, 0 falliti, 0 ignorati. DB dedicato al subagente. |
| T18: `dotnet restore <progetto test> --locked-mode --source https://api.nuget.org/v3/index.json`, poi `dotnet test <progetto test> --no-restore` | 0 | 68 passati, 0 falliti, 0 ignorati, compresi retry e idempotenza, deduplica e revisioni con fixture sintetiche. DB dedicato fresco. |
| T18: probe `--fake-bbox` | 0 | Corpo compatto sintetico convalidato. |
| T18: prima prova PWA live, wire compatto prima dell'ultimo allineamento strict | 1 | Sparky validato e revisione raggiunta in 87 s. 25/25 frammenti con box, testo+box corrispondenti 19/22 a IoU 0,50. Solo 3 righe semantiche, intestazione assente e conferma disabilitata. |
| T18: replica PWA live sullo schema finale strict | 1 | Sparky validato e revisione raggiunta in 63 s. 25/25 frammenti con box, 17/22 a IoU 0,50, 14/22 a IoU 0,75. Tre righe semantiche e intestazione non verificata. Zero revisioni pubblicate. |
| `docker run --rm --network none <gitleaks CI> dir --config /repo/.gitleaks.toml --redact /repo` | 0 | Scansione del worktree, zero rilevazioni. |
| `docker stop bbasket-t18-codex-test` e cleanup Compose T18 del subagente | 0 | DB temporaneo e stack live dedicato rimossi. |

La prova live ha confermato che le tre righe sono già nel checkpoint validato. Il mapper applicativo scarta data, valuta e totale con `UnverifiedFiscalHeader`; nessuna riga è stata scartata con `InvalidFragmentReference`. Conferma, ledger pubblicato, storico e duplicato live NOT RUN. Nessuna attestazione di copertura automatica. Desktop Chrome sullo stack finale. Le prove manuale e browser mobile fake di T17 restano le evidenze pregresse; non ripetute nello stack live finale. [Evidenza e comandi live](../evidence/20261130-T18-wire-live.md).

## Consegne e decisioni

- [Handoff codice e test](20261130-T18-wire-codex.md). Contratto provider più corto, proiezione nel tipo di checkpoint applicativo preesistente, pin `receipt-extract-v1` conservato. Nessuna migrazione o API pubblica nuova.
- [Handoff verifica e smoke](20261130-T18-verify-codex.md). Esiti aggregati, conferma manuale esplicita, stop con exit non zero per run incompleti.
- Diagnostica schema limitata a keyword e percorsi definiti dal contratto. Nessun campo o valore generato dal modello nei log.
- Handoff recuperati dallo stesso worktree e diff verificato. Nessun commit, merge o push in questa sessione. Head locale e remoto T18 `8efedbc`; il diff di sessione risiede nel worktree T18.

## Ripresa

1. Dopo l'approvazione del tentativo a due chiamate, assegnare T18 a un agente Sol/medium e la prova a un agente Sol/low. Bloccare la versione applicativa e il budget di due chiamate per segmento prima di scrivere. Addestramento o cambio provider non richiesti.
2. Separare trascrizione e localizzazione dalla classificazione dei frammenti. La seconda chiamata riceve solo testo e ID di frammenti, con riferimenti convalidati. Mantenere box, ledger, schema dei checkpoint applicativi, versione del job e retry idempotente. Rieseguire unit e prova PWA annotata fino a revisione, conferma, ledger, storico e duplicato.
3. Dopo G2, avviare T19 (retailer) e T20 (catalogo/tassonomia) in parallelo con ownership distinta e migrazioni EF serializzate.

Il worktree principale è su `5816206`, un commit indietro e con `AGENTS.md` modificato e `.codex/` non tracciata. `dev` contiene un file preesistente non tracciato. Le modifiche di sessione risiedono nel worktree T18.
