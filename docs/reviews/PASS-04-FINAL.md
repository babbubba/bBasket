# bBasket — passata 4: rapporto finale di approvabilità

Data: 2026-11-29. Baseline oggetto del riesame: [3.1-draft, 2869b9d](https://github.com/babbubba/bBasket/commit/2869b9d85046f8c2f471d76289d5876d5c5501cb). Output: **3.2 — reviewed candidate**. Branch docs/slice-01-plan. Revisione dei 30 documenti esistenti, con correzioni trasversali e questo rapporto aggiuntivo. Revisore: assistente che ha prodotto la documentazione; seconda lettura critica, non revisione indipendente di terza parte.

## Verdetto
**Approvabile come baseline per avviare M0, previa approvazione esplicita del committente e prompt operativo separato.** Nessun difetto documentale bloccante residuo identificato nel riesame; non equivale a prova di assenza di errori. Non ancora autorizzata l'implementazione produttiva, la migrazione DB, il rilascio o il merge su main. G0a/G0b…G6 PENDING; tutti i 36 task TODO. Nessun test su codice, dispositivo o Sparky eseguito. Versioni installate, licenze, accessi e compatibilità non verificati sperimentalmente. Non dichiarare pronto per il pubblico o gli store. In M0 si congelano le decisioni fisiche/contratti essenziali, poi si procede senza ulteriore passata documentale obbligatoria se approvato.

## Metodo
Rilettura del contenuto GitHub al commit fissato: README, AGENTS, INDEX, spec 01–08 + glossario, ADR, execution (backlog/board/trace/workflow/task packet e 7 milestone), handoff, evidence, audit 2 e correzioni 3. Confronto di C/H/M/L con fonti normative, percorsi U1–U8, milestone, gate e confini Slice 01. Verifiche statiche programmatiche su candidate tree; nessun hardware, build o test runtime. Riferimenti abbreviati 01…08 = docs/spec; Txx = docs/execution/tasks/Mx; ADR = docs/adr/DECISIONS.md. Audit precedente immutato: [37 findings](PASS-02-AUDIT.md), [registro passata 3](PASS-03-CORRECTIONS.md).

## Verifica delle 37 criticità
Stato di seguito = copertura **documentale**, non chiusura di difetti di implementazione. Le 37 righe dell'audit e del registro passata 3 corrispondono per ID. M-06/M-09 e altre verifiche tecniche hanno procedure definite ma prova live ancora pendente.
| ID | Esito del riesame / verifica futura | Fonti normative e task |
|---|---|---|
| C-01 | Integrata; grant curator separato e auth HTTP reale A/B, no impersonation | 02/03/07, ADR-10/21, T03/08/34 |
| C-02 | Integrata; pointer immutabile, draft separata, void terminale e lineage | 03/04/07, ADR-09, T07/16/18 |
| C-03 | Integrata; unico ledger counted, manual fragment, exact vs discrepancy | 03/04/05, ADR-12, T15/16 |
| C-04 | Integrata; pending/relink/backfill/withdraw, autorizzazione e approvazione | 03/06/07, ADR-11/20, T24/28 |
| H-01 | G0a/b distinti, ingresso M1 esplicito, mock non prova | 08, T01–04 |
| H-02 | M2 personal, M3 catalog, M4 market; stub M1 vs full AI M2 | 02/04/05/08, T11/12/18/25/28 |
| H-03 | GTIN vs code retailer, FK e validità scoped | 03, T19/20/21 |
| H-04 | Verified alias riusa formato non stampato; ambiguità non auto-match | 03/05, T21/26 |
| H-05 | Duplicate decision e idempotency persisted | 03/04/07, T13/16 |
| H-06 | Fragments/schema/coverage/evidence e semantic freeze | 04/05, T04/12/14 |
| H-07 | Page/tiling/coverage backend, budget, partial review | 02/04/05, T02/09/14 |
| H-08 | Decimal lexical/API, exact ledger, scale/rounding M0 | 03/04/07, T04/15 |
| H-09 | Promo/personal/unknown distinto, tender ≠ sconto | 06, T27/28 |
| H-10 | Numerator/denominator/basis/rule snapshot | 03/06, T27 |
| H-11 | Contributi per tipo, grant/DTO sanitized, revoca | 02/03/06/07, T24/28/34 |
| H-12 | Bundle/pending reuse/bulk preview, price approval policy proposta | 03/06/07, T24/26/28 |
| H-13 | Upload staging/commands/version/errors/auth e freeze per feature | 07, T04/13/16 |
| H-14 | Multi-basis, private manual/no job, version/provenance | 03/05/06, T30–32 |
| H-15 | EXIF derived, raw off/TTL, void vs purge, backup restore | 02/07, T09/34 |
| H-16 | Eval pilot, frozen holdout, denominatori, stage smoke, A/B | 05/08, T02/33 |
| M-01 | G4/G5 indipendenti, ownership contratti; gate logic esplicita | BACKLOG/08, T15/23 |
| M-02 | 104 R/T mappings biunivoci | TRACEABILITY, 36 task |
| M-03 | Indice/milestone anchor, task packet, board locks | INDEX/WORKFLOW |
| M-04 | Manual no-photo/no job, retry diff non sovrascrive edit | 04/07, T13/17 |
| M-05 | Single worker + lease/fence + budget persisted | 02/05, T10/12 |
| M-06 | Procedura vision documentata; prova reale NOT RUN | 05/08, T02 |
| M-07 | Minimal taxonomy seed e unknown proposal | 03, T20/23 |
| M-08 | Spesa per periodo/store/valuta, no budget/forecast | 01/06/07, T29 |
| M-09 | Procedura Android auth/HTTPS documentata; prova reale NOT RUN | 02/07/08, T03/35 |
| M-10 | Gate states, no waiver live/Must/security, closing task no circularity | 08/WORKFLOW |
| M-11 | Local time vs UTC, EUR pilot, no FX | 01/03/04, T04/15 |
| M-12 | Additive schema, single owner, freeze invariants | 02/03, T04/07 |
| M-13 | Active locks, handoff transfer/rescue e resume canonico | WORKFLOW/BOARD/TEMPLATE |
| M-14 | Checklist future cloud, nessuna implementazione anticipata | 01/ADR-18 |
| L-01 | Glossario canonico EN code/IT UI | GLOSSARY |
| L-02 | Indici/anchors e decision log owner/evidence M0 | INDEX/BACKLOG/ADR/T04 |
| L-03 | Stato 3.2 nei documenti attivi, report storici immutati | README/AGENTS/BOARD/LATEST |

## Criticità residue identificate e corrette in questa passata
| ID | Gravità documentale | Problema e rischio | Correzione / test futuro |
|---|---|---|---|
| F-01 | Alta | Formato mancante poteva essere trattato come ignoto anche con alias verificato; requisito centrale non dimostrato | 03/05/08: VerifiedAlias, formato valido non stampato, private pending reuse; AL-05 T21/T26 |
| F-02 | Alta | Curatore globale senza boundary preciso e revoca concorrente | 02/03/07: grant distinto, projection autorizzata/sanitizzata, lock authorization, no raw receipts altrui; SEC-06 T08/T24/T34 |
| F-03 | Alta | Void non definiva invalidazione di bozze/job, rischio late confirm | 03/04: stato terminale, fence atomic, no resurrection, audit; REC-11 T10/T16 |
| F-04 | Alta | Raw fragment/manual event e included discount non pienamente canonici, tolleranza interpretabile come exact | 03/04/05: eventKey, parent counted, manual origin, Reconciled exact, no auto-confirm, coverage; T14–16 |
| F-05 | Alta | Fonte prezzo, backfill, dedup/reauthorize e quantità per unità non determinati | 03/06: 1 observation per source/revision/rule, backfill, deterministic approval policy proposta, withdraw/reverify; PR-07 T27/T28 |
| F-06 | Alta | G0a/G0b e prerequisito fake M1 ambigui; G1 richiedeva fake provider definito T12 | 02/08/AGENTS/WORKFLOW: admission esplicita, stub M1/full fake M2; gate closing no loop; T02/T03 non eseguibili BLOCKED |
| F-07 | Alta | Schema vision non esponeva lista raw completa e coverage verificabile | 04/05: fragments/evidence, backend validates expected segments, invalid/truncated no success; T12/T14 |
| F-08 | Media | Auth route/cache/logout e private nutrition manuale incompleti | 02/06/07: auth UI, no-store e clear state, manual no job, B global profile only; T06/T08/T30/T32 |
| F-09 | Media | Spesa eccezioni/void/pagamenti incompleti e valuta poco chiare | 01/04/06: declared vs computed, void excluded, incomplete payments, EUR pilot no FX; T29 |
| F-10 | Media | Gate finale e prove reali nutrizione/ripristino non del tutto allineati | 08/T31/T34/T36: G5 live smoke, G6 private deploy/restore e acceptance, no waiver obbligatori |
| F-11 | Media | Processo sessione/lock e gate-closing task potevano risultare circolari | AGENTS/WORKFLOW/TASK-PACKET/HANDOFF: canonical worktree, transfer, closing evidence before gate |
| F-12 | Media | Freeze M0 troppo aperto per avviare Codex | M0 checklist owner/output e gate acceptance; nessuna generazione prematura di tutti gli endpoint |

## Scope e scelte tecnologiche
Confermato: Angular + Ionic + Capacitor mobile-first/web desktop, .NET 10 LTS, PostgreSQL/EF, modular monolith, single worker/PG queue, object storage abstraction, quattro specialisti runtime su harness comune e orchestratore deterministico; MAF e tool calling facoltativi solo con beneficio misurato. Nessun nuovo framework o servizio obbligatorio. Catalogo/alias/formati/nutrizione verificati e prezzi di mercato globali da subito come modello; acquisti, fonti, bozze, immagini, preferenze privati per workspace. Proposte private non sono copie del catalogo. App privata con identità reali, non cloud pubblico. Slice 02 dispensa/lotti/scadenze non implementata; future lotti referenziano line identity/revision. No signup, pagamenti servizio, iOS/store release, sync offline, budget, vettoriale o microservizi. Approccio compatibile con obiettivo finale, non una garanzia di scalabilità pubblica o compatibilità installata.

## Controlli statici e limiti
Sul candidate verificati: 30 documenti originari recuperati, 36 ID unici, 14 requisiti, 104 mapping in entrambe le direzioni, taskboard/dipendenze coerenti, nessuna dipendenza mancante o in avanti (quindi nessun ciclo nell'ordinamento), 8 gate PENDING, effort 64–127 ore, 37 finding mappati, path Markdown e anchor task senza errori, nessuna corrispondenza alle regex mirate per IP interni/credenziale nota. Controllo mirato non equivale a secret scanner completo. Rapporto aggiunto come 31° file; verificarne leggibilità e link sul commit finale. Gate/test IDs sono pianificati, non risultati di esecuzione. Fonti ufficiali da verificare in M0, non si dichiarano versioni aggiornate o compatibilità effettiva senza prova.

## Decisioni M0 e autorizzazioni ancora pendenti
- Approvazione baseline 3.2 e prompt operativo M0; C-01…04 direzioni già approvate, nuove policy/chiarificazioni proposte da validare.
- T01/T04: version matrix con fonti ufficiali, auth meccanismo e ruoli, ERD/FK/ledger/source constraints, scale/rounding, contribution publication policy, retention e fixture; stima aggiornata. Decision log owner/evidence/approval. G0a richiede approvazione.
- T02/T03: autorizzazione uso Sparky, modello vision/protocollo/licenza/budget reale; dispositivo Android camera/auth/upload HTTPS e toolchain. G0b richiede prove vere e compatibilità con G0a; se assenti BLOCKED, non mock. Dopo G0a soltanto eccezione fake/manuale M1/M2 esplicitamente autorizzata, stop prima G2.
- Eval target pilot (20 ricevute/3 insegne + 10 label proposti), soglie accuracy/latency e holdout da approvare; disponibilità reale non verificata. G6 non pronto.
- Stima conservata 64–127 h assistite + review (non benchmark e non calendario garantito); nuove precisazioni possono richiedere ricalibrazione M0. Nessun codice, test runtime o deploy avviato.
- Policy cloud futura rimane deferred; pubblico solo dopo privacy, security, cost, capacity e store gate.

## Avvio coding agent dopo approvazione
Leggere AGENTS.md → docs/INDEX.md → docs/execution/TASKBOARD.md → docs/handoffs/LATEST.md. Aprire [T01](../execution/tasks/M0.md#t01), poi solo sezioni necessarie. Il prompt separato stabilisce autorizzazione per M0 e commit/push/deploy. Non avviare codice produttivo prima dei gate. Ogni sessione/subagente produce handoff; coordinatore aggiorna board ed evidence. Non ripetere una review documentale generale già conclusa: risolvere solo blocker concreti M0.
