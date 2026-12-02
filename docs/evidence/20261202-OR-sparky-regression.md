# Evidenza OR-sparky — regressione live Sparky/llama.cpp del commit d39764a

- Data: 2026-12-02. Worktree `bBasket-or-sparky`, branch `feature/or-sparky`, codice `d39764a` (nessuna modifica al codice). Nessuna chiamata OpenRouter; installazione personale (`bbasket-personal-*`) non toccata (restata `Up`/healthy per tutta la prova).
- Stack isolato `bbasket-orsparky-8af46906` (immagini `bbasket-orsparky-{api,web}:8af46906` costruite dal worktree, porta 127.0.0.1:58471, subnet 172.30.250.0/24), account sintetico, profilo Sparky privato (endpoint/chiave fuori Git, non riportati), `Ai__Sparky__DisableThinking=true`. Il profilo di sviluppo contiene solo Qwen: in una copia temporanea è stata aggiunta la voce modello `LFM2.5-VL-3B-GGUF` (specialista ReceiptTranscriber, vision verificata, senza structured output).
- Fixture: una sola immagine sintetica generata per l'occasione (scontrino fittizio, 6 righe, totale 11,90, 900x1300 JPEG). Nessuno scontrino reale. Dati grezzi non conservati.

## Comandi ed esiti

| # | Comando | Exit | Esito |
|---|---|---|---|
| 1 | `Start-LiveStack.ps1` (copia con nomi progetto `bbasket-orsparky-*`; build + `up --wait` + provisioning account) | 0 | PASS, 35 s |
| 2 | Selezione specialisti via API admin (login, `GET /admin/ai/models`, 5 `PUT /admin/ai/specialists/*`) con TLS node non verificato solo su loopback (la catena del certificato locale è rifiutata da `fetch` di Node: `CERT_SIGNATURE_FAILURE`; Chrome nello smoke usa il pin SPKI) | 0 | 5/5 `200`. Modelli esposti: Qwen (4 specialisti) e LFM (ReceiptTranscriber), entrambi `visionVerified` |
| 3 | `receipt-live.mjs ... --auto` (Chrome, PWA reale) | 1 | login PASS, upload+complete PASS (202, 1,4 s), estrazione fino a revisione PASS (58 s); passo UI di revisione automatica FAIL (`locator.innerText` timeout 30 s, fase `review`) |
| 4 | Query `processing.ai_usage_calls` / `processing.jobs` via psql | 0 | vedi sotto |
| 5 | `docker compose down --volumes --remove-orphans`, `docker rmi` immagini del progetto, rimozione cartelle scratch | 0 | nessun container/volume/rete/immagine `orsparky` residuo |

## Risultato dell'estrazione (API aggregata dallo smoke)

`status=NeedsReview`, 6 righe estratte (6/6 con frammenti, riquadri e importo), 14 frammenti, 23 evidenze (23/23 con box), 0 avvisi, copertura completa, intestazione completa (insegna, data, totale, valuta, numero documento), 1 immagine, nessun duplicato. Lavoro `Succeeded`, 5 chiamate usate su budget 11, nessun `last_error`, nessun errore/fail/crit nei log API, nessun `Truncated`/`InvalidSchema`/`DeadlineExpired`. Durata del lavoro ~57 s.

## Ledger `processing.ai_usage_calls` (5 righe)

| Specialista | Provider | Modello richiesto | Costo | Token in/out | Latenza | Provider/validazione |
|---|---|---|---|---|---|---|
| ReceiptTranscriber | Sparky | LFM2.5-VL-3B-GGUF | NotApplicable (cost_usd null) | 1978 / 297 | 5,7 s | Succeeded / Validated |
| ReceiptTranscriber | Sparky | LFM2.5-VL-3B-GGUF | NotApplicable | 1978 / 224 | 3,9 s | Succeeded / Validated |
| ReceiptExtractor | Sparky | Qwen3.5-35B-A3B-GGUF | NotApplicable | 1716 / 795 | 16,4 s | Succeeded / Validated |
| ProductResolver | Sparky | Qwen3.5-35B-A3B-GGUF | NotApplicable | 855 / 761 | 12,7 s | Succeeded / Validated |
| MerchandiseClassifier | Sparky | Qwen3.5-35B-A3B-GGUF | NotApplicable | 2747 / 918 | 15,7 s | Succeeded / Validated |

Aggregato: 5 righe, 5 `NotApplicable`, 0 con `cost_usd`, 0 provider diversi da Sparky. `actual_model` è null per Sparky (comportamento atteso: non c'è routing upstream). `call_ordinal` null.

## Conclusione

Il percorso LFM (trascrittore, 2 tile) + Qwen (estrattore, resolver, classificatore) funziona come nello smoke X2: job completato, scontrino estratto, nessun errore provider, ledger registrato con costo NotApplicable. Il NutritionExtractor non è esercitato da questo smoke (nessun flusso nutrizione).

## Non verificato / limiti

- Il passo UI automatico di revisione/conferma di `receipt-live.mjs --auto` è fallito per timeout di un selettore; non indagato (fuori dallo scopo della regressione provider; non si esclude un problema dello script o dell'immagine sintetica minima). Conferma scontrino, storico e duplicato non provati in questa sessione.
- Una sola immagine sintetica semplice: latenze non confrontabili con i documenti reali di X2 (38-195 s).
- Pannello admin/dashboard di utilizzo OpenRouter non esercitato.
