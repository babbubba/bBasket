# Handoff 20261208 / OR05 / catalogo modelli in browser (subagente)

- Timestamp UTC: 2026-12-08
- Parent session ID / task packet path: coordinatore, prompt di chiusura OR05
- Handoff file destination and transfer to coordinator: `docs/handoffs/20261208-OR05-catalog-browser.md` nel worktree `bBasket-or05`
- Active lock paths / claimed UTC: nessuno
- Autore/role: subagente
- Requested / actual model ID and effort: Sonnet 5.5, effort basso (richiesto) / come richiesto; escalation 0, deleghe 0
- Usage metrics: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD: `docs/or05-close`, `bcaa78d`, nessun commit; diff non committato = solo questo file
- Assigned task, R IDs, gate, owner: OR05, punto aperto «ricerca/selezione modelli»
- Stato proposto: DONE candidate
- Handoff precedenti consultati: 20261202-OR05-OR06-ui, 20261204-OR11-data-policy, 20261207-F2-admin-ai-reasoning-ui
- Spec/ADR consultate: ADR-34/35, `OpenRouterCompatibility` (regole di compatibilità lette, non modificate)

## Scope e risultato
Verifica in browser di `/admin/ai` contro un mock Node temporaneo (fuori dal repo, non committato) che serve il build di `src/frontend/dist` e simula solo `auth/me`, `auth/csrf`, `admin/ai/{providers,models,models/refresh,specialists,providers/OpenRouter/settings}` con le forme del client generato. Catalogo sintetico: 8 modelli OpenRouter (testo, visione, omni senza prezzo, gratuito senza ZDR, reasoning obbligatorio, solo budget/effort, contesto 4096, caps null) e 2 Sparky. Non-scope: catalogo reale, OpenRouter live.

| Criterio | Esito | Prova |
|---|---|---|
| Elenco modelli dinamico da `GET /admin/ai/models` | PASS | picker con 8 modelli OpenRouter, nomi/slug dal mock |
| Filtro per requisiti dello specialista (ReceiptTranscriber = immagine) | PASS | con «Solo compatibili» solo 4 modelli con immagine; senza filtro i 4 testuali sono disabilitati, badge «Non compatibile» e motivo `image_input_missing`; click su disabilitato = nessuna selezione |
| Filtri Gratuiti / Visione / Output strutturato | PASS | 1 / 4 / 7 risultati attesi |
| Ricerca testuale (nome o slug, case-insensitive) | PASS | «omni» → 1, «SYNTH/TEXT» → 1, nessun match → messaggio vuoto |
| Ordinamenti prezzo/contesto/nome | PASS | ordine verificato; prezzo N/D in coda |
| Prezzi input/output per 1M, «N/D» se assente | PASS | es. `$0.80/1M · $2.40/1M`, `N/D` |
| Selezione + salvataggio | PASS | `PUT /admin/ai/specialists/ReceiptTranscriber`, `If-Match "1"`, CSRF presente, body `{provider:OpenRouter, model:synth/vision-budget, reasoning:{mode:Effort,effort:high}, maxOutputTokens:null}`; riga «Attuale» aggiornata |
| Sparky per altro specialista | PASS | ProductResolver → `qwen-synth-text`: body solo `{provider:Sparky, model}`, nessun reasoning; fieldset solo «Disattivato» con nota |
| Reasoning (F2 1): modi limitati alle capacità | PASS | modello obbligatorio: Disattivato e Effort disabilitati con motivo |
| Reasoning (F2 2): selezione legacy | PASS | «non specificato», select «Scegli il reasoning…», errore locale finché non scelto |
| Reasoning (F2 3): errori locali | PASS | budget 100, budget lascia <256, generazione 100000 → messaggi corretti; codici 422 del server non simulati |
| Reasoning (F2 6): badge policy e avviso ZDR | PASS | badge «protetta», «Nessun endpoint ZDR» e avviso `:free` |
| Temi e viewport | PASS | 1366 scuro, 375 chiaro e scuro: nessuno scroll orizzontale (scrollWidth = innerWidth) |

## Modifiche
Nessuna al codice: nessun difetto trovato. Unico file toccato: questo handoff.

## Test ed evidenze
| Comando | Ambiente | Exit | Esito | Evidenza |
|---|---|---|---|---|
| `npm ci` e `npm run build` (src/frontend) | Node locale | 0 / 0 | PASS | bundle generato |
| `npm run lint`, `npm run typecheck` | idem | 0 / 0 | PASS | nessun codice modificato |
| Browser su mock (porta 4777, fermato a fine prova) | pane integrato, 1366 scuro; 375 chiaro/scuro | — | PASS | richieste osservate dal log del mock |
Nota: nella console, errori di registrazione dello script del service worker (NG05604): artefatto del mock (nessun `ngsw.json`), non della pagina.

## Blocchi/rischi
NOT RUN: catalogo reale (cache 15 minuti, 60 s tra refresh), refresh con errori 429/503/`catalog_stale`, risposte 422 reali del salvataggio, OpenRouter e Sparky live, tema chiaro a 1366 px. La compatibilità del mock replica `OpenRouterCompatibility.Evaluate` ma è scritta a mano: la UI è provata sul contratto, non sul server.

## Ripresa
Proposta: OR05 da REVIEW a DONE per UI e filtri; la prova sul catalogo reale resta parte di OR-G2/G4 (chiave e autorizzazione). Non rifare la verifica mock. Checklist: diff reviewed, tests recorded, secrets excluded, handoff persisted, coordinator notified.
