# Handoff M3 / R3-interpret-regression / backend-AI

- Timestamp UTC: 2026-12-01.
- Parent session ID / task packet path: coordinatore M3, regressione trovata nello smoke live G3 (foto supermercato R3) dopo X1; limiti in [T18](20261201-T18-live-coordinator.md) e [X1](20261201-X1-anomalies.md).
- Handoff file destination: questo file, worktree `bBasket-r3fix` (branch `fix/r3-interpret`).
- Active lock paths / claimed UTC: rilasciati (`Ai/AiContracts.cs`, `Ai/AiConfigurationStore.cs`, `Ai/Schemas/*`, test AI/assembler).
- Autore/role: subagente backend/AI (indagine bounded, non benchmark).
- Requested / actual model ID and effort: sonnet / high; actual Unknown.
- Escalation / delegation count: 0 / 0.
- Usage metrics: NOT AVAILABLE.
- Branch/worktree, start HEAD, end HEAD: `fix/r3-interpret`, start `51fb946` (dev), end = commit di chiusura (vedi `git log`).
- Assigned task, R IDs, gate, owner: fix regressione interpretazione (R-02/R-04), post-G3 live.
- Stato proposto: DONE candidate (replay live dell'interpreter eseguito; smoke PWA end-to-end a carico del coordinatore dopo merge).
- Handoff precedenti consultati: T18 live coordinator, X1.
- Spec/ADR consultate: nessuna modifica di spec.

## Scope e risultato

Obiettivo: capire perche' la foto R3 e' passata da 4/4 righe articolo (T18, v2) a 1 riga con `DroppedEvent:TokenOutsideCitedFragments` x3 (v3) e correggere con la modifica deterministica minima. Non-scope: benchmark OCR, altri scontrini, la copertura di righe informative finali.

**Causa radice: formulazione del prompt v3, non l'assemblatore ne' la numerazione dei token.** Il modello cita i frammenti giusti (descrizione + riga prezzo) ma, con il testo v3, indica come importo token di righe successive: per i tre articoli N14/N15/N16 (il primo e il terzo di forma `integer`, il secondo il prezzo del quarto articolo) invece dei propri N7/N9/N11. L'assemblatore li scarta correttamente (fuori dai frammenti citati; allargamento non applicabile perche' sono citati da un altro evento o non adiacenti): nessun errore dell'assemblatore, nessun off-by-one sistematico.

Evidenza (stessa evidenza ricostruita dai 76 frammenti memorizzati: 76 frammenti, 72 token; Qwen3.5-35B-A3B-GGUF, temperature 0, thinking off, json_schema strict; 9 chiamate Sparky in totale):

| Prompt / schema | Token importo dei 4 articoli | Righe / anomalie dall'assemblatore reale |
|---|---|---|
| v3 / v3 (replay x2, identici) | 3 errati + 1 corretto | 1 riga, 3 `TokenOutsideCitedFragments` |
| v2 / v2 (T18) | 4 corretti | 4 righe, 0 anomalie di scarto (3 `UncoveredAmount` senza Info) |
| v2 prompt / v3 schema (isola schema) | 4 corretti | 4 righe |
| v3 prompt / v2 schema (isola prompt) | 3 errati | 3 righe, 5 scarti (3 `TokenOutsideCitedFragments`, 2 `MissingToken`) |
| v2 + solo frase `Info` | 3 errati | 1 riga, 3 scarti |
| v2 + `Info` + frase precisione importo | 4 corretti | 4 righe, 0 scarti |
| v3 + frase precisione importo | 4 corretti | 4 righe, 0 scarti |
| **v4 (repo, esito finale)** | **4 corretti** | **4 righe, 1 sconto, 1 pagamento, 0 scarti, 2 `UncoveredAmount`** |

Lo schema non c'entra (stesso difetto con schema v2); basta la presenza dell'istruzione `Info` nel prompt per far derivare i token degli articoli. Il temperature 0 rende i replay ripetibili (2 run v3 identici).

## Modifiche

- `Ai/AiContracts.cs`: contratto `receipt-interpret-v4` = v3 con una frase sull'Item: "Include the article description fragment and the fragment printing its own line amount for an Item; its amount token is listed in one of those two fragments." Resta la regola di copertura/`Info` di X1. Commento nel codice con la ragione (non rimuovere la frase).
- `Ai/Schemas/receipt-interpret-v4.json`: copia identica di v3 (file v3 mantenuto).
- `Ai/AiConfigurationStore.cs` (`ResolvePinAsync`): la versione del contratto e' codice, non scelta salvata. Le revisioni di configurazione AI memorizzano `version` per specialista; con il bump v3 -> v4 ogni chiamata dell'extractor sarebbe fallita `InvalidInput` finche' un amministratore non risalvava la configurazione. Ora il pin risolto prende la versione del contratto corrente (modello/provider restano quelli salvati).
- Assemblatore invariato di proposito: un token importo sbagliato non viene "riparato" (niente importi inventati, nessun token riusato, nessuna perdita silenziosa: resta l'anomalia).
- Nessuna migrazione EF, nessuna modifica API/OpenAPI.

## Test ed evidenze

| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| `run-tests.ps1 -Worktree bBasket-r3fix` (restore + probe mirato) | .NET 10, PostgreSQL 18.7 effimero | 0 | PASS | 1/1 probe locale temporaneo (non committato) |
| `run-tests.ps1 -Worktree bBasket-r3fix -SkipRestore` (suite completa) | idem | 0 | PASS | 250/250 (incl. 1 probe locale poi rimosso: 249 nel repo) |
| Nuovi: `Items_between_article_code_rows_are_accepted_when_each_names_its_own_price_token`, `An_item_whose_amount_token_belongs_to_a_later_row_is_dropped_with_an_anomaly_and_never_repaired` | layout sintetico (codice/descrizione/prezzo su colonne) | 0 | PASS | `ReceiptReferenceAssemblerTests` |
| Nuovo: `Receipt_interpreter_v4_keeps_the_v3_schema_and_the_amount_token_rule_found_by_live_replay` | contratto | 0 | PASS | `AiHarnessTests` |
| Esteso: `Admin_selection_is_private_validated_versioned_and_does_not_change_queued_job_pins` (revisione con versione contratto obsoleta si risolve alla corrente) | PostgreSQL | 0 | PASS | `AiConfigurationHttpTests` |
| Replay live v4 sul testo R3 | Sparky, Qwen3.5-35B-A3B-GGUF | n/a | 4/4 articoli, 0 scarti | tabella sopra |

Nessun dump privato nel repo: evidenze, risposte e testo dei frammenti restano nella cartella scratch locale fuori repository. Stack live non ricostruito ne' ridistribuito: lo smoke PWA su R3 e' da rieseguire dopo il merge.

## Blocchi/rischi

- Restano 2 `UncoveredAmount` su righe finali dell'R3 (riepilogo carta/ricevuta, 2 frammenti): il modello non le cita come `Info` con v4. Gia' presenti nella run live con v3 (stesse 2 righe). Non sono una regressione; e' una revisione rapida legittima. Eventuale miglioramento della copertura Info = lavoro separato con propria misura.
- La sensibilita' del modello al wording e' un rischio generale: ogni modifica del prompt interpreter va riprovata con replay mirato (token degli articoli) prima del merge. Il test di contratto blocca solo la rimozione accidentale della frase.
- Dopo il merge, le revisioni di configurazione AI esistenti (pin v3) funzionano senza risalvare grazie al fix di `ResolvePinAsync`; i job gia' accodati usano il pin della loro revisione, con versione contratto corrente.
- Budget Sparky: 9 chiamate su 12 usate.

## Ripresa

Prossimo passo atomico: merge su `dev`, ricostruire lo stack live e rieseguire lo smoke PWA su R3 (atteso 4 righe articolo e 1 sconto in review). NON rifare: replay per token/offset (esclusi), benchmark OCR, riparazione automatica del token nell'assemblatore. Checklist: diff reviewed, tests recorded, secrets excluded, handoff persisted, coordinator notified. Il coordinatore aggiorna board/LATEST; subagente non li modifica.
