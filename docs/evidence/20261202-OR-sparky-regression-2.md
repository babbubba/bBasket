# Evidenza OR-sparky-2 — regressione live Sparky dopo ADR-34 (impostazioni provider da DB)

- Data: 2026-12-02. Worktree `bBasket-or-sparky2`, branch `feature/or-sparky-2`, base `dev` 4b7440a (backend non modificato; unica modifica di codice: `tests/smoke/live-sparky/receipt-live.mjs`). Nessuna chiamata OpenRouter. Nessun container `bbasket-personal-*` in esecuzione/toccato; `bbasket-orui-*` e altri stack restati `Up`.
- Procedura come `20261202-OR-sparky-regression.md`: stack isolato `bbasket-orsparky2-485b9a2a` (immagini `bbasket-orsparky2-{api,web}:485b9a2a` costruite dal worktree, 127.0.0.1:58471, subnet 172.30.250.0/24), account sintetico, profilo Sparky privato (copia temporanea con la voce `LFM2.5-VL-3B-GGUF` per ReceiptTranscriber, poi cancellata), `Ai__Sparky__DisableThinking=true`. Endpoint/chiavi non riportati. Verifica TLS di Node disattivata solo per lo script admin su loopback.
- Fixture: solo immagini sintetiche generate per l'occasione (3 scontrini fittizi a 6 righe, 900x1300 JPEG, diversi tra loro per evitare il duplicato, tranne la ripetizione voluta della prima; 1 etichetta nutrizionale generata ma NON usata). Nessuno scontrino reale.

## Esiti

| # | Passo | Exit | Esito |
|---|---|---|---|
| 1 | Start-LiveStack (copia con prefisso `orsparky2`; build + up --wait + provisioning) | 0 | PASS, 142 s |
| 2 | API admin: login, `GET /admin/ai/models` (Qwen: 4 specialisti; LFM: ReceiptTranscriber; entrambi `visionVerified`), 5 `PUT /admin/ai/specialists/*` | 0 | 5/5 `200`; selezioni lette: LFM per ReceiptTranscriber, Qwen per gli altri 4, provider Sparky |
| 3 | `GET /admin/ai/providers/sparky/settings` | 0 | `200`: `source=deployment` (anche url/enabled/apiKey source `deployment`), `version=0`, enabled/configured/available true, `hasApiKey=true`, nessun campo con la chiave (solo `apiKeySource/hasApiKey/apiKeyUnreadable`), `lastTest=null` |
| 4 | `POST .../sparky/settings/test` (GET /models, gratuito) | 0 | `200 ok`, `status=ok`, `httpStatus=200`, `latencyMs=144` (177 ms lato client) |
| 5 | `GET /admin/ai/providers` | 0 | Sparky enabled/configured/available; OpenRouter `disabled` |
| 6 | `receipt-live.mjs --auto` prima della correzione (immagine 1) | 1 | estrazione PASS (71 s), poi FAIL `locator.innerText` 30 s in fase `review` (riprodotto) |
| 7 | idem dopo la correzione, immagine 1 ricaricata (duplicato) | 0 | PASS: estrazione 54 s, selezione righe 6/6, duplicato rilevato e scartato (`Unpublished`), 0 errori browser |
| 8 | idem, immagine 2 (contanti con resto) | 1 | estrazione e correzione PASS; FAIL in fase `confirm` (vedi sotto: solo «Conferma con scostamento» disponibile) |
| 9 | idem, immagine 3 (pagamento elettronico) | 0 | PASS completo: estrazione 54 s, quadratura «Quadra», 0 avvisi, copertura completa, selezione righe 6/6, correzione salvata, conferma `201`, revisione pubblicata (Reconciled, 14.00/14.00), storico: 1 «Confermato», 0 errori browser |
| 10 | Teardown `docker compose down --volumes --remove-orphans`, `docker rmi`, cartelle scratch | 0 | nessun container/volume/rete/immagine `orsparky2` residuo, scratch vuota |

## Ledger `processing.ai_usage_calls` (stack intero)

5 job `Succeeded` (uno per upload; 5 upload, uno scartato come duplicato), 25 righe, tutte provider Sparky, `NotApplicable`, `cost_usd` null, provider `Succeeded`, validazione `Validated`.

| Specialista | Modello | Righe | Token in medi | Token out medi | Latenza media (min–max) |
|---|---|---:|---:|---:|---|
| ReceiptTranscriber | LFM2.5-VL-3B-GGUF | 10 | 1978 | 202 | 4,0 s (2,1–9,4) |
| ReceiptExtractor | Qwen3.5-35B-A3B-GGUF | 5 | 1452 | 920 | 16,9 s (14,1–24,0) |
| ProductResolver | Qwen3.5-35B-A3B-GGUF | 5 | 857 | 746 | 12,5 s (12,0–13,0) |
| MerchandiseClassifier | Qwen3.5-35B-A3B-GGUF | 5 | 2687 | 964 | 17,0 s (16,5–17,9) |

Wall foto-revisione: 54–71 s. Il percorso LFM + Qwen funziona come prima di ADR-34. `actual_model` null per Sparky (atteso).

## Obiettivo 2: timeout del passo UI di revisione

Causa: difetto dello SCRIPT, non dell'app. Dopo il redesign la revisione non ha più `.totals .receipt-tag` (da cui il timeout di `locator.innerText`): la quadratura è `.review-quadrature .badge`, le anomalie sono sotto `.review-anomalies`, le righe articolo stanno nel tab «Articoli» e il pannello duplicato nel tab «Anomalie»; l'elenco personale è la tabella `.receipt-table` con `.badge` («Confermato»), non più `.receipt-inbox .receipt-tag`.
Correzione minima a `tests/smoke/live-sparky/receipt-live.mjs`: selettori sopra, click sul tab «Articoli» prima del controllo righe, click sul tab «Anomalie» prima della decisione sul duplicato. Verifica: run 7 (duplicato) e 9 (conferma + storico) PASS. Ramo `--interactive`: aggiornato solo il selettore dello storico, non rieseguito.

Osservazione (non difetto dell'app, non indagata): l'immagine 2 (CONTANTI 15,00 / RESTO 1,00 su totale 14,00) è stata estratta con «Resto» come voce non registrata e pagamento applicato 15,00 (`ChangeWithoutTender`); l'app offre correttamente solo «Conferma con scostamento» e lo script `--auto` (conferma normale) si ferma lì, al punto `confirm`. L'immagine 1 aveva avvisi `DroppedReference`/`IncompleteCoverage`/`PaymentMethodFromLabel` (stessa causa probabile). Qualità di estrazione del resto in contanti su fixture sintetica; non determinismo non escluso.

## Obiettivo 3: NutritionExtractor

NON COPERTO. Il flusso (`POST /nutrition/captures/photo`) richiede un prodotto verificato o una proposta privata (`productId`/`proposalId`), cioè setup di catalogo/autorizzazioni non economico; chiuso su richiesta del coordinatore. Nessuna riga `NutritionExtractor` nel ledger.

## Non verificato / limiti
- Log API non analizzati per errori dopo i run (SQL verboso); nessun `error_code` rilevato nel ledger.
- Latenze su immagini semplici, non confrontabili con documenti reali.
- Conferma con scostamento e pannello admin OpenRouter non esercitati.
