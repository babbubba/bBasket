# T18 prova LIVE PWA con Sparky (parziale, sanitizzata)

Stato: **estrazione live raggiunta, conferma e persistenza NON ancora provate.** Nessun testo di scontrino, importo, segreto, URL privato o percorso della foto reale in questo file. Modifiche non committate sul worktree `bBasket-t18` (base 7c30b3c).

## Ambiente
Stack Compose isolato `bbasket-t18-live-3da935fb` (api + web + postgres, immagini `bbasket-t18live-*:3da935fb` per non ritaggare quelle dell'utente), porta HTTPS 58461, subnet 172.30.251.0/24 (proxy .10), segreti in cartella temporanea nuova, un account sintetico `live@t18-live.invalid` (workspace proprio, `ConfirmReceiptDiscrepancy` + `AiConfigurationAdmin`). Modello: Qwen3.5-35B-A3B su Sparky privato, selezionato per i 4 specialisti. Browser: Chrome 158 via `playwright-core@1.65.1`, fiducia al solo certificato dello stack con `--ignore-certificate-errors-spki-list`. Foto reale autorizzata a pagina singola (1536x2048).

## Passi
| # | Passo | Esito | Note |
|---|---|---|---|
| 1 | Build immagini + `up --wait` + provisioning account (exit 0 ciascuno) | PASS | build e avvio nello stack isolato |
| 2 | `verify-sparky-compose.mjs` (exit 0): API nel container raggiunge Sparky, discovery, 4 selezioni versionate | PASS | |
| 3 | PWA: login, "Acquisisci foto", upload della foto, `complete` 202, attesa elaborazione Quartz | PASS | upload 1,1–2,7 s |
| 3b | Estrazione live con esito utile | **FAIL** (vedi difetti) | 8 run; solo il run 5 ha prodotto un risultato validato |
| 4 | Revisione: righe, riquadri, quadratura, conferma, storico, ledger psql, duplicato | **NON COMPLETATO** | UI riga/riquadri verificata solo nel run 5 (3 righe); conferma mai raggiunta (nessun importo di riga estratto, intestazione vuota) |
| 5 | Metriche dai log API | PASS | tabella sotto |

## Metriche per chiamata provider (ReceiptExtractor, 1 pagina, input 388 616 byte)
| Run | Configurazione | Durata provider | Token in/out | Esito |
|---|---|---:|---|---|
| 1 | thinking attivo, max out 4096 | 163,5 s | n/d | Truncated (finish=length, output 0) |
| 2-4 | thinking off, max 4096 | 62,4 / 62,4 / 68,0 s | 3330 / 3696 | InvalidSchema (3 run identici, temp 0) |
| 5 | + istruzione data ISO | 67,5 s | 3402 / 3458 | **Validated** |
| 6 | + istruzioni su kind/readStatus/righe | 71,2 s | n/d | Truncated a 4096 token |
| 7-8 | max out 8192 | 71,9 / 70,6 s | 3490 / 4285 | InvalidSchema |

Sparky è stato lento solo nel run 1 (thinking attivo). Nessun 429/5xx/timeout di rete: gli esiti negativi sono determinati da contratto/modello, non da indisponibilità. Wall time upload-revisione 63-74 s.

Run 5 (unico validato): 20 frammenti (20/20 con bbox), 27 evidenze (27/27 con box), 3 righe estratte dal modello (3/3 con frammenti e box; selezione UI evidenzia i riquadri per 3/3 righe, 20 riquadri totali). Il modello ha restituito però: 22 righe leggibili attese ma solo 3 righe senza importo di riga; tutti i frammenti `kind=Other`; tutte le evidenze `readStatus=Unreadable`. Conseguenza nel mapper: intestazione (data, totale, valuta) scartata come `UnverifiedFiscalHeader`, righe con `UnknownEconomicClaim` e importo mancante. Quadratura "Da verificare", conferma non abilitata. Nessuna riga confermata, nessuna revisione pubblicata, nessun ledger.

## Difetti trovati e correzioni (non committate)
1. **Thinking del modello consuma il budget di output** (run 1, Truncated a 163 s). Causa: Qwen3.5 ragiona prima di rispondere. Correzione: `DisableThinkingHandler` (aggiunge `chat_template_kwargs.enable_thinking=false` solo alle POST `/chat/completions`), attivato dall'opzione server-side `Ai:Sparky:DisableThinking` (default false). Nel profilo privato serve `Ai__Sparky__DisableThinking=true` (qui impostato nell'override dello stack, non nel profilo dell'utente). File: `Ai/AiProviders.cs`, `Ai/AiDeployment.cs`, `Ai/AiRegistration.cs`. Test: `Disable_thinking_handler_adds_template_flag_only_to_chat_requests`.
2. **Diagnosi InvalidSchema cieca**: il log riportava solo il codice. Correzione: `AiFailure.Detail` con keyword, percorso JSON e tipo/lunghezza (e maschera cifra/lettera per stringhe fino a 12 caratteri) dei nodi non conformi, senza valori; loggato da `AiHarness`. File: `Ai/AiTypes.cs`, `Ai/AiHarness.cs`. Test: `Invalid_schema_reports_keywords_and_paths_without_model_values`.
3. **Data in formato non ISO** (run 2-4): il modello emetteva `gg-mm-aaaa` nonostante l'istruzione; il server non applica il `pattern`. Correzione di prompt in `Ai/AiContracts.cs` (esempio e conversione esplicita). Effetto: run 5 validato.
4. **Istruzioni aggiunte per kind/readStatus/righe** (run 6-8, `AiContracts.cs`) hanno prodotto più output: a 4096 token Truncated, a 8192 token (limite portato a 8192) InvalidSchema perché il modello scrive `vatRate` come "NN%" (pattern numerico) e riempie `evidence` di righe e pagamenti oltre `maxItems`. **Questa è la versione attualmente nel worktree e non produce un risultato validato.**

## Da dove ripartire
- In `AiContracts.cs` (istruzione Receipt) specificare: `vatRate` come numero senza `%` oppure null; `lines/adjustments/payments[].evidence` sempre `[]` (già detto ma non rispettato); eventualmente rimuovere la frase su kind/readStatus se riporta Truncated. Il modello tende a scegliere l'ultimo valore degli enum (`Other`, `Unreadable`): valutare di definire la semantica nel prompt (tentata nel run 6-8) o di ridurre/riordinare gli enum nello schema.
- Il budget 8192 token a ~50 token/s resta dentro il timeout provider di 180 s solo con ~4,3k token in uscita. Verificare dopo ogni modifica del prompt.
- Poi completare i passi 4 (conferma con attestazione, storico, `select count(*)` sul ledger, secondo upload per duplicato) con `receipt-live.mjs` (già gestisce conferma normale/con scostamento).
- L'intestazione è scartata se l'evidenza non è `Exact` e contenuta in un frammento (`ReceiptExtractionMapper.ReadHeader`): comportamento corretto per progetto, dipende dalla qualità del modello.

## Non verificato
Conferma, attestazione, revisione pubblicata, storico personale, ledger via psql, secondo upload identico (duplicato), copertura riquadri sul risultato completo (22 righe), quadratura con totale dichiarato/calcolato.

## Test eseguiti (da directory esterna, `dotnet test ... --no-restore`)
`FullyQualifiedName~AiHarnessTests|FullyQualifiedName~ReceiptExtraction`: exit 0, 21 superati, 0 falliti, 5 ignorati (test `ReceiptExtraction` che richiedono Postgres, ignorati per ambiente). Il test di suite completa non è stato eseguito.

## Ripetere la prova
```powershell
./tests/smoke/live-sparky/Start-LiveStack.ps1 -SparkyProfileDirectory <dir con sparky.env e sparky-api-key> -Scratch <cartella temporanea vuota>
# stampa PROJECT, SECRETS, ACCOUNT
$env:NODE_EXTRA_CA_CERTS = "<SECRETS>/tls-root.pem"
node <profilo>/verify-sparky-compose.mjs https://localhost:58461 <ACCOUNT> <profilo>/sparky.env   # seleziona il modello per i 4 specialisti
npm install playwright-core@1.65.1   # in una cartella fuori dal repository
$env:SPKI = node tests/smoke/live-sparky/spki.mjs "<SECRETS>/tls-certificate.pem"
node tests/smoke/live-sparky/receipt-live.mjs https://localhost:58461 <ACCOUNT> <foto.jpeg> <playwright-core/index.mjs> <risultato.json>
# dopo una modifica al codice: docker compose --project-name <PROJECT> build migrate; up -d --no-build --force-recreate api; restart web
docker compose --project-name <PROJECT> down --volumes --remove-orphans   # solo il proprio progetto; poi eliminare la cartella segreti
```
Variabili Compose necessarie nella shell: `COMPOSE_FILE` (compose.yaml + override generato), `COMPOSE_PATH_SEPARATOR=;`, `BBASKET_PRIVATE_DIR`, `BBASKET_HTTPS_PORT`, `BBASKET_EDGE_SUBNET`, `BBASKET_PROXY_IP` (lo script le imposta solo nel proprio processo). Dopo `up --force-recreate api`, riavviare `web` (nginx tiene l'IP precedente, 502).

## File modificati non committati
`src/backend/bBasket.Infrastructure/Ai/{AiContracts,AiDeployment,AiHarness,AiProviders,AiRegistration,AiTypes}.cs`, `tests/bBasket.Api.Tests/AiHarnessTests.cs`; nuovi: `tests/smoke/live-sparky/{Start-LiveStack.ps1,receipt-live.mjs,spki.mjs}`, `docs/evidence/T18-live-pwa.md`.
