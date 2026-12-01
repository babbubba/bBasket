# Handoff T33-specialists / T33 / subagent

- Timestamp UTC: 2026-12-01 (sessione interrotta dal coordinatore per quota)
- Parent session ID / task packet path: coordinatore bBasket, `docs/execution/tasks/M6.md#t33`
- Handoff file destination and transfer to coordinator (source + canonical path): `docs/handoffs/20261201-T33-specialists.md` sul ramo `feature/t33-specialist-smoke`
- Active lock paths / claimed UTC: nessuno posseduto dal subagente
- Autore/role: subagent
- Requested / actual model ID and effort: Unknown / Sonnet 5.5, effort Unknown
- Escalation / delegation count: nessuna / 0
- Usage metrics: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD: `feature/t33-specialist-smoke`, `C:\source\repos\babbubba\bBasket-t33`, start `1c265ad`, end = ultimo commit del ramo pushato
- Assigned task, R IDs, gate, owner: T33, R-08/R-11, G6 (input), AI/QA
- Stato proposto: REVIEW (INCOMPLETE nei punti sotto)
- Handoff precedenti consultati: G3/G5/T18 evidenze
- Spec/ADR e versione consultate: spec 05 (Routing obbligatorio, Eval lean), M6 T33

## Scope e risultato
Pilota annotato su 6 scontrini reali (4 insegne, 3 della stessa) e 4 etichette (rieseguite). Report per specialista in `docs/evidence/20261201-T33-specialists.md`.
Criteri: specialisti reali con chiamate/latenza/esiti/limiti per tipo — PASS (evidenza); alias noto senza chiamate testuali (R6d: 3 alias, 2 saltati, resolver 3 righe invece di 6) — PASS live, solo stessa foto; ignoto → classificazione — PASS; nutrizione reale — PASS (rerun uguale a G5); campione scarso e niente metriche inventate — registrato. Non completato: riuso alias su un secondo documento reale, latenza fine di 3 run, indagine differenze somma righe di R4/R5.

## Modifiche
- `02abc51` fix(ai): `AiContracts.Products` MaxOutputTokens 2048→4096 + test guardia in `ProductResolverTests`. Rimuove `Truncated` ma **non** i fallimenti dei lotti da 20 righe (`InvalidOutputReference`, `InvalidSchema`, 4/4 lotti da 20 falliti, ≤9 righe 10/10 ok): difetto aperto, serve decisione (lotti più piccoli, validazione per elemento, ID locali).
- Evidenza + indice evidenze + questo handoff.

## Test ed evidenze
| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| `run-tests.ps1 -Filter ProductResolverTests` | PostgreSQL 18.7, SDK 10 | 0 | 27/27 | focused |
| `run-tests.ps1 -SkipRestore` (suite) | idem | 0 | 330/330 | evidenza T33 |
| Live: 6 scontrini + ripetizioni (R4b,R5b,R6b/c/d,R2c/d) su stack privato | Sparky reale | n/a | vedi evidenza | privato |
| Live: 4 etichette NutritionExtractor | Sparky reale | n/a | 9/9, 9/9, 9/9, 8/8 | evidenza T33 |
Non eseguito: fake smoke nuovo, A/B, repair, tool calling.

## Blocchi/rischi
- Stack privato `bbasket-nutrition-live-4dad57ca`: il container api è stato ricreato con immagine `bbasket-t33-api:fix1` (override privato `override-t33.yaml`); dati live (catena/negozio/alias/prodotti sintetici di T33, selezioni admin v5) restano nel DB dello stack. Nessun altro progetto compose toccato.
- Dati privati in `C:\Users\fcavallari\AppData\Local\bBasket\private\t33-20261201` (risultati, script, log).
- Nota: il commit non contiene trailer co-autore (AGENTS.md).

## Ripresa
1. Decidere il difetto dei lotti da 20 righe (spec 05 dice 20/batch): consigliato validazione per elemento o lotti ≤10; poi rieseguire R4/R5.
2. Se si vuole prova di riuso alias su secondo documento: servono due scontrini reali della stessa insegna con righe comuni e data successiva alla validità alias.
Non rifare: pilota base, rerun etichette. Checklist: diff reviewed (solo doc + AiContracts + test), tests recorded, secrets excluded (nessuna foto/testo/endpoint), handoff persisted; coordinatore da avvisare e aggiorna board/LATEST.
