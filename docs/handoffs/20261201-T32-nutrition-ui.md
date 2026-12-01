# Handoff T32-nutrition-ui / T32 (parte manuale) / subagent frontend

- Timestamp UTC: 2026-12-01
- Parent session ID / task packet path: coordinatore M4/M5; packet nel prompt del coordinatore (task T32, docs/execution/tasks/M5.md#t32)
- Handoff file destination and transfer to coordinator (source + canonical path): `docs/handoffs/20261201-T32-nutrition-ui.md` committato su `feature/t32-nutrition-ui` nel worktree `C:\source\repos\babbubba\bBasket-t32`
- Active lock paths / claimed UTC: nessuno; worktree rilasciato
- Autore/role (coordinator/subagent): subagente frontend
- Requested / actual model ID and effort (Unknown if not exposed), profile, routing reason: sonnet / medium richiesti; actual Unknown; UI Angular parte manuale
- Escalation (prior attempts, cause, next model) / delegation count: nessuna / 0
- Usage metrics if exposed: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD (or uncommitted diff): `feature/t32-nutrition-ui`, start `9641bdc`, end vedi `git log` (commit codice + commit handoff)
- Assigned task, R IDs, gate, owner: T32 Nutrition UI, solo percorso manuale; R-02, R-10; G5 NON chiudibile qui (serve il percorso foto con T31); owner Frontend
- Stato proposto (DONE candidate / REVIEW / BLOCKED / INCOMPLETE): REVIEW (parte manuale); T32 INCOMPLETE finche' manca la foto
- Handoff precedenti consultati: `20261201-T30-nutrition.md` (sezione Ripresa/T32), `20261201-T26.2-proposals-ui.md`, `20261201-T26.1-catalog-ui.md`
- Spec/ADR e versione consultate: AGENTS.md (baseline 3.4), M5.md T32, 06-prices-nutrition.md (Nutrizione), 07-api-ui.md

## Scope e risultato
Obiettivo: UI manuale per nutrizione. Non-scope: foto/camera/estrazione (T31), E2E/live smoke, modifica backend/contratto.
- Dettaglio prodotto del catalogo: «Valori nutrizionali» con profili globali approvati, una tabella per colonna (100 g / 100 ml / porzione con quantita' o «porzione non dichiarata»), valori con unita' e qualificatore («tracce», «< 0,5 g», «non indicato»; mai 0 per null), versione e validita', toggle «storico» (`includeHistory`). Un errore nel caricamento non nasconde il prodotto.
- Pagina `/nutrizione` (owner): elenco catture proprie (stato, bundle, numero warning, data), nuova tabella (ricerca prodotto verificato riusando `searchCommercialProducts`, formato opzionale), editor multi-colonna con aggiunta/rimozione colonne e righe, selettore qualificatore con limite per «meno di», unita' per nutriente dalla allowlist del server, warning del validatore mostrati inline dopo il salvataggio, salva (POST/PUT con `expectedVersion`), invio al curatore (disabilitato senza autorizzazione Nutrition o con modifiche non salvate, con link a Impostazioni), scarto con conferma. Catture inviate non riapribili: sola lettura. Un valore «Valore» lasciato vuoto non viene inviato (mai zero).
- Impostazioni: aggiunto il toggle «Valori nutrizionali» (tipo `Nutrition`).
- Revisione catalogo: item `NutritionProfile` mostrato come tabelle da `fields.profile` + nome prodotto/formato globali; approva/rifiuta/conflitto invariati; nessuna immagine ne' dato workspace (il DTO non li contiene).
- Route `/nutrizione` in `routes.ts`, link in home, `deploy/local/nginx.conf`, `tests/smoke/compose-http.mjs`.
Criteri: lettura globale approvata e tabelle PASS (build/typecheck, non provati a runtime); privacy owner-only PASS per costruzione (nessun dato privato esposto altrove; verifica reale con test backend T30); E2E/privacy con immagini NOT RUN (foto assente).

## Modifiche
- Nuovi: `src/frontend/src/app/nutrition/{nutrition.ts,html,css}`, `shared/nutrition.ts` (allowlist nutrienti con etichette italiane, formattazione valori, componente `nutrition-table`, testi warning).
- Modificati: `catalog/{catalog.ts,html,css}`, `curation/{curation.ts,html}`, `settings/settings.ts`, `shared/problems.ts` (messaggi italiani per i codici di validazione nutrizione, `NutritionProfile` in `itemTypes`), `routes.ts`, `home.html`.
- Fuori frontend (consentito): `deploy/local/nginx.conf`, `tests/smoke/compose-http.mjs`.
- Nessuna modifica a backend, `openapi/api-v1.json`, `src/app/api/generated/**`.
- Nota: la select dei nutrienti elenca l'intera allowlist del server (duplicata in `shared/nutrition.ts`): se il backend cambia l'elenco va allineata.

## Test ed evidenze
| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| `npm ci` (src/frontend) | Node locale | 0 | PASS | console |
| `npm run lint` | idem | 0 | PASS | console |
| `npm run typecheck` | idem | 0 | PASS | console |
| `npm run api:check` | idem | 0 | PASS | client coerente |
| `npm run build` | idem | 0 | PASS | bundle generato, nessun warning |
Non eseguiti: test unitari/E2E (non esistono per queste pagine), verifica nel browser con backend (nessun ambiente avviato), live smoke compose. Dati solo sintetici. La UI e' verificata solo staticamente.

## Blocchi/rischi
- Mapping delle warning `basis` (`Per100g`, `Portion 30 g`...) basato sul codice del validatore; non provato contro risposte reali.
- Bozza per prodotto in proposta (`proposalId`): l'UI crea catture solo per prodotti verificati; le catture esistenti per proposta si aprono ma il nome prodotto e' generico.
- `locked` si basa su `status`/`bundleStatus`: se il backend consente PUT in altri stati l'UI resta piu' restrittiva.
- Conflitti con T28/T31: nessuno (file disgiunti).

## Ripresa
- Parte foto (dopo T31): nel componente `nutrition/nutrition.ts` aggiungere l'azione «Foto etichetta» in `newCapture()` (accanto alla scelta prodotto): upload immagini, poll del job di T31, poi `open(capture)` sulla cattura creata con origine `Photo` (bozza gia' compilata: `setEditor` la mostra e le warning arrivano in `capture.warnings`); mostrare `imageCount`/origine nell'elenco e, per la review, le immagini solo al proprietario. Servono endpoint di upload/job di T31 nel client rigenerato.
- Da fare per G5: E2E/privacy con immagine privata inaccessibile a curatore/altro workspace e smoke modello reale; approvazione/revoca visibili da UI (revoca = Impostazioni › Nutrition).
- NON rifare: tabelle condivise `nutrition-table`, mapping messaggi, rotta/nav.
Checklist: diff reviewed, tests recorded, secrets excluded, handoff persisted, coordinator notified tramite report finale. TASKBOARD e LATEST non modificati.
