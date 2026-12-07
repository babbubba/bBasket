# Handoff 20261207 / F2 / subagent (UI admin AI: reasoning, budget, verifica contratto)

- Timestamp UTC: 2026-12-07
- Parent session ID / task packet path: coordinatore, prompt operativo F2 (feature/or-reasoning-robustness)
- Handoff file destination and transfer to coordinator (source + canonical path): `docs/handoffs/20261207-F2-admin-ai-reasoning-ui.md` nel worktree; il coordinatore lo integra
- Active lock paths / claimed UTC: ownership `src/frontend/src/app/admin/*`
- Autore/role (coordinator/subagent): subagent F2
- Requested / actual model ID and effort: Sonnet 5.5, effort basso / Unknown
- Escalation / delegation count: nessuna / 0
- Usage metrics: NOT AVAILABLE
- Branch/worktree: worktree-agent-af3c952e4fffb1d6c; start HEAD 3c34aa9 (il worktree partiva da 948cf78, riportato con reset); end HEAD vedi commit
- Assigned task, R IDs, gate, owner: F2 task 1-5 (nessun R ID di spec)
- Stato proposto: DONE candidate (browser non verificato da me: checklist sotto)
- Handoff precedenti consultati: 20261207-B1-reasoning-budget.md
- Spec/ADR consultate: ADR-34/35 (nei commenti del codice), AGENTS.md

## Scope e risultato

| Criterio | Esito | Prova |
|---|---|---|
| 1. Selezione specialista: reasoning (Disattivato/Effort/Budget/Default modello) + budget di generazione, solo modi ammessi dalle capacità, Sparky solo Disattivato con nota, legacy «non specificato (revisione precedente)», codici di errore mappati | PASS (build/typecheck) | `ai-admin.html` fieldset «Reasoning e budget», `ai-reasoning.ts` |
| 2. Capacità e avvisi di compatibilità in Italiano (lista modelli e modello selezionato) | PASS (build) | `capabilitySummary`, `warningLabel` |
| 3. «Controllo raggiungibilità» e «Verifica contratto» distinti, conferma a pagamento, solo ReceiptExtractor/OpenRouter, risultato completo | PASS (build) | `ai-contract-check.*` |
| 4. Tabella chiamate: budget richiesto, reasoning richiesto (etichette), token utili con «derivato» | PASS (build) | `ai-usage.html/.ts` |
| 5. Policy dati OpenRouter in evidenza (badge protetta/permissiva) e NoCompliantEndpoint in italiano | PASS (build) | blocco `.policy` in `ai-admin.html` |

Non tentato: test automatici (il frontend non ha runner di unit test per l'admin) e verifica nel browser.

## Modifiche

- `ai-reasoning.ts` (nuovo): etichette dei codici reasoning, avvisi, check, failure code, messaggi dei codici di salvataggio/verifica (400/422/429/409), opzioni dei modi per capacità, validazione locale (256..32768; budget reasoning >= 256 e <= generazione - 256), conversione draft/richiesta.
- `ai-admin.ts/.html/.css`: draft esteso (mode, effort, budget, maxOut); `changed` considera i nuovi campi; il PUT invia `reasoning`/`maxOutputTokens` solo per OpenRouter (Sparky/Fake: niente, vale il deploy); al cambio modello un modo non più ammesso torna al primo ammesso (visibile nel form); lettura aggiuntiva `GET providers/OpenRouter/settings` per la policy dati effettiva (se fallisce: badge «non disponibile», nessuna ipotesi); capacità e avvisi nel picker e nel modello selezionato; riga «Reasoning/Budget di generazione» nella selezione attuale; `explainAdmin` usa i nuovi codici.
- `ai-contract-check.ts/.html/.css` (nuovo): due azioni. Il controllo di raggiungibilità dice che non certifica il contratto. La verifica contratto usa i valori del modulo anche non salvati, chiede conferma (una chiamata a pagamento su scontrino sintetico), è disabilitata con motivo se non ReceiptExtractor/OpenRouter o se il modulo non è valido; esito: esito, finish reason, schema, reasoning/budget richiesto, token in/out/reasoning/utili (misurati o derivati), headroom % e token, costo, latenza, modello e provider effettivi, check e avvisi.
- `ai-usage.ts/.html`: colonne Budget richiesto, Reasoning richiesto (+ token di reasoning), Token utili con badge «derivato» se `visibleOutputMeasured=false`; esito per `ReasoningBudgetExhausted`/`Truncated`.
- Nessuna modifica a file generati o `openapi/api-v1.json`.

## Test ed evidenze

| Comando | Ambiente | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| `npm ci` (src/frontend) | node 26.13.0 | 0 | PASS | dipendenze installate |
| `npm run lint` | node 26.13.0 | 0 | PASS | eslint + routes:check |
| `npm run typecheck` | node 26.13.0 | 0 | PASS | ngc --noEmit |
| `npm run build` | node 26.13.0 | 0 | PASS | bundle generato |
| `npm run api:check` | node 26.13.0 | 0 | PASS | client in linea con OpenAPI |

Non eseguiti: verifica in browser desktop 1366 / mobile 375, tema chiaro/scuro (non disponibile in questa sessione); nessuna chiamata live ai provider.

## Checklist browser per il coordinatore

1. `/admin/ai` a 1366px e 375px, tema chiaro e scuro: nessuno scroll orizzontale; fieldset «Reasoning e budget» leggibile; opzioni disabilitate con motivo.
2. ReceiptExtractor su OpenRouter: scegliere un modello con reasoning obbligatorio (Disattivato disabilitato), uno senza reasoning (solo Disattivato), uno con effort (select effort) e con budget (campo token). Salvare e controllare «Reasoning: …» e «Budget di generazione» nella selezione attuale.
3. Errori: budget reasoning 100 (messaggio locale), budget > generazione-256, generazione 100000; verificare i messaggi del server (422) cambiando modello dopo aver scelto Effort.
4. Selezione legacy (reasoning null): «non specificato (revisione precedente)».
5. Sparky: solo Disattivato, nota «Sparky usa l’impostazione del deploy», nessun campo budget; il salvataggio non invia reasoning.
6. Badge policy dati protetta/permissiva sopra il fieldset; con modalità protetta un modello senza ZDR mostra l’avviso e il badge «Nessun endpoint ZDR».
7. «Controllo raggiungibilità» (testo che non certifica) e «Verifica contratto» (dialogo di conferma a pagamento, esito completo, 429/409 con messaggio); verifica disabilitata per altri specialisti.
8. `/admin/ai/usage`: nuove colonne e badge «derivato».

## Blocchi/rischi

- Il controllo di raggiungibilità esistente fa anch'esso una chiamata minima fatturata: il testo dice «chiamata minima» senza conferma (comportamento invariato).
- Per Sparky la UI non invia mai `reasoning`/`maxOutputTokens`: coerente con B1 (solo Off, nessun pin).
- Capacità sconosciute (catalogo vuoto/modello non in catalogo): consentito solo «Disattivato» con invito ad aggiornare il catalogo; se il backend le accettasse comunque, la UI è più restrittiva.
- Placeholder del budget: se il budget è già fissato non c'è il default del contratto da mostrare (l'API restituisce solo il valore effettivo): si mostra «default del contratto».
- Salvando una selezione legacy dopo aver cambiato altro viene applicato il reasoning scelto nel form (Disattivato di default): indicato da una nota nel form.

## Ripresa

Prossimo passo: verifica in browser con la checklist; poi integrazione. Non rifare: nulla da rigenerare nel client. Checklist: diff reviewed, tests recorded, secrets excluded, handoff persisted, coordinator notified.

## Fix review (dopo acc481f)

- HIGH 1: la verifica a pagamento parte da uno snapshot (`pending`) preso in `ask()`; la conferma si chiude con messaggio se il modulo cambia (effect sulla chiave del candidato); uno snapshot non valido chiude la conferma con messaggio invece di tornare in silenzio.
- MEDIUM 2: selezione legacy = modo `null` finché l'admin non sceglie (select con «Scegli il reasoning…»); `validateFields` richiede la scelta e verifica il modo contro `modes(selection)`; `save` non invia mai un modo disabilitato o assente.
- MEDIUM 3: alertdialog con focus spostato nella conferma, `aria-describedby`/titolo, Escape annulla, focus restituito al pulsante; esiti con `role="status"`.
- MEDIUM 4: con budget di generazione vuoto il budget di reasoning è validato contro il default del contratto (`effectiveMaxOutputTokens`, solo se non c'è un valore fissato), per salvataggio e verifica.
- LOW 5: campi token `type="text" inputmode="numeric"` con `parseTokens`. LOW 6: effort salvato non più offerto normalizzato in `draftOf` con suggerimento; `changed` lo conta come modifica. LOW 7: `chooseProvider` no-op se invariato. LOW 9: già coperto, `ApiClient` annulla le richieste alla distruzione (controller condiviso con `options()`).
- Esiti: lint 0, typecheck 0, build 0, api:check 0. Browser non verificato.
