# Taskboard — stato operativo unico

Baseline 3.4 consolidata; decisioni funzionali approvate, Slice 01 autorizzata per milestone. Coordinatore unico writer. Stati TODO/READY/IN_PROGRESS/REVIEW/BLOCKED/DONE; READY solo autorizzazione+dipendenze+gate, DONE dopo evidenza. G0a/G0b separati, M1 richiede G0a+G0b PASS; eccezione esplicita dopo G0a consente fake/manuale M1/M2, stop prima di G2; G4/G5 indipendenti dopo G3. [Backlog](BACKLOG.md).

| Task | Milestone | Stato | Owner/session | Dipendenze | Evidenza/handoff | Blocco | Updated UTC | Model/effort effettivi |
|---|---|---|---|---|---|---|---|---|
| [T01](tasks/M0.md#t01) | M0 | DONE | M0-A | — | [audit](../handoffs/20261129-1724Z-M0A-T01-coordinator.md) | — | 2026-11-29 | — |
| [T02](tasks/M0.md#t02) | M0 | DONE | vision | T01 | [vision e box](../evidence/20261130-T02-T18-bbox.md) | contratto applicativo completo da verificare in T18 | 2026-11-30 | Unknown |
| [T03](tasks/M6.md#t03) | M6 | TODO | — | T01,T29,T32 | [spike](../evidence/T03-android.md) | differito a M6 | 2026-11-30 | Unknown |
| [T04](tasks/M0.md#t04) | M0 | DONE | contracts | T01 | [contratti](../evidence/T04-M0-contracts.md) | — | 2026-11-29 | Unknown |
| [T05](tasks/M1.md#t05) | M1 | DONE | M1-B | T04 | [handoff](../handoffs/20261130-T05-backend.md) | — | 2026-11-30 | Unknown |
| [T06](tasks/M1.md#t06) | M1 | DONE | M1-P | T04 | [handoff](../handoffs/20261130-T06-pwa.md) | — | 2026-11-30 | Unknown |
| [T07](tasks/M1.md#t07) | M1 | DONE | M1-DB | T05 | [handoff](../handoffs/20261130-T07-schema.md) | — | 2026-11-30 | Unknown |
| [T08](tasks/M1.md#t08) | M1 | DONE | M1-AUTH | T05,T07 | [handoff](../handoffs/20261130-T08-identity.md) | — | 2026-11-30 | Unknown |
| [T09](tasks/M1.md#t09) | M1 | DONE | M1-T09 | T05,T07,T08 | [handoff](../handoffs/20261130-T09-storage.md) | — | 2026-11-30 | Unknown |
| [T10](tasks/M1.md#t10) | M1 | DONE | M1-T10 | T05,T07,T08 | [handoff](../handoffs/20261130-T10-quartz.md) | — | 2026-11-30 | Unknown |
| [T11](tasks/M1.md#t11) | M1 | DONE | M1-OPS | T05,T06,T07,T08,T09,T10 | [handoff](../handoffs/20261130-T11-compose.md) | — | 2026-11-30 | Unknown |
| [T12](tasks/M2.md#t12) | M2 | DONE | M2-T12 | T11 | [handoff](../handoffs/20261130-T12-harness.md) | — | 2026-11-30 | Unknown |
| [T13](tasks/M2.md#t13) | M2 | DONE | M2-T13 | T11 | [handoff](../handoffs/20261130-T13-receipts.md) | — | 2026-11-30 | Unknown |
| [T14](tasks/M2.md#t14) | M2 | DONE | M2-VISION | T12,T13 | [handoff](../handoffs/20261130-T14-extractor.md) | prova live rinviata a T18 per eccezione | 2026-11-30 | Unknown |
| [T15](tasks/M2.md#t15) | M2 | DONE | M2-LEDGER | T13 | [handoff](../handoffs/20261130-T15-ledger.md) | — | 2026-11-30 | Unknown |
| [T16](tasks/M2.md#t16) | M2 | DONE | M2-PUBLISH | T13,T15 | [handoff](../handoffs/20261130-T16-revisions.md) | — | 2026-11-30 | Unknown |
| [T17](tasks/M2.md#t17) | M2 | DONE | M2-PWA | T06,T13,T15,T16 | [handoff](../handoffs/20261130-T17-pwa-receipts.md) | — | 2026-11-30 | Unknown |
| [T18](tasks/M2.md#t18) | M2 | DONE | M2-OCR | T14,T15,T16,T17 | [evidenza live](../evidence/20261201-T18-live-two-stage.md), [handoff](../handoffs/20261201-T18-live-coordinator.md) | — | 2026-12-01 | claude-opus-5-5/Unknown |
| [T19](tasks/M3.md#t19) | M3 | DONE | M3-T19 | T18 | [handoff](../handoffs/20261201-T19-retailers.md) | proposte utente e idempotenza POST catalogo rinviate a T24; match indirizzo solo esatto | 2026-12-01 | Unknown |
| [T20](tasks/M3.md#t20) | M3 | DONE | M3-T20 | T18 | [handoff](../handoffs/20261201-T20-catalog.md) | merge `e6c41ae`, 90/90; proposte utente, Idempotency-Key, merge prodotti e unicità nome brand/prodotto rinviati a T24 | 2026-12-01 | sonnet/medium richiesto; effettivo Unknown |
| X1 | M3 | DONE | M3-X1 | T18 | [handoff](../handoffs/20261201-X1-anomalies.md) | merge `27f67a8` (migrazione rigenerata su T20), 114/114. Interpret `receipt-interpret-v3` aggiunge `Info`: smoke live breve da fare al G3 per escludere falsi `UncoveredAmount` | 2026-12-01 | sonnet/high richiesto; effettivo Unknown |
| [T21](tasks/M3.md#t21) | M3 | DONE | M3-T21 | T19,T20 | [handoff](../handoffs/20261201-T21-aliases.md) | merge con 186/186; collisioni alias verificati bloccate da gist (409), override privati per workspace, pg_trgm solo candidati; FK proposal_id, chiusura validità e Idempotency-Key a T24 | 2026-12-01 | sonnet/high richiesto; effettivo Unknown |
| [T22](tasks/M3.md#t22) | M3 | DONE | M3-T22 | T12,T21 | [handoff](../handoffs/20261201-T22-resolver.md) | merge `16b4225`, 212/212; contratto v1 con prompt `product-resolve-it-1`; candidato = AIProposal sempre in review; tassonomia classificatore su pg_trgm limitato | 2026-12-01 | sonnet/medium richiesto; effettivo Unknown |
| [T23](tasks/M3.md#t23) | M3 | DONE | M3-T23 | T20,T12 | [handoff](../handoffs/20261201-T23-classifier.md) | merge `601e328`, 137/137; contratto v1 invariato con prompt `merchandise-it-1`; validazione ID candidati per elemento nel classificatore (harness controlla solo correlationId); retrieval tassonomia da passare a pg_trgm dopo T21 | 2026-12-01 | sonnet/medium richiesto; effettivo Unknown |
| [T24](tasks/M3.md#t24) | M3 | DONE | M3-T24 | T19,T20,T21 | [handoff](../handoffs/20261201-T24-proposals.md) | fasi A+B integrate (240/240): proposte/bundle, autorizzazioni versionate, coda curatore sanificata, approvazione idempotente sotto lock, revoca sole-source → review, Idempotency-Key su scritture catalogo, proposta da riga, auto-link bozze del solo workspace proponente, relink esplicito con anteprima (nuova revisione non economica), merge con redirect, 400→380 con FormatChanged. Limiti: ogni membro attivo può concedere autorizzazioni (Slice 01, un owner); anteprima relink non paginata; identificativi/codici sul vecchio formato non chiusi (review FormatNotValid) | 2026-12-01 | sonnet/high richiesto; effettivo Unknown |
| [T25](tasks/M3.md#t25) | M3 | DONE | M3-T25 | T16,T21,T22,T23,T24 | [handoff](../handoffs/20261201-T25-orchestration.md), [live](../evidence/20261201-G3-live-smoke.md) | routing negozio→alias→resolver (solo ignoti)→classifier (solo non classificati), suggerimenti AI solo in review, checkpoint/fence, riserva risoluzione (tetto 28); verificato live R1/R3 | 2026-12-01 | sonnet/high richiesto; effettivo Unknown |
| [T26](tasks/M3.md#t26) | M3 | DONE | M3-T26.1/T26.2 | T17,T24,T25 | [T26.1](../handoffs/20261201-T26.1-catalog-ui.md), [T26.2](../handoffs/20261201-T26.2-proposals-ui.md), [G3 A→B](../evidence/20261201-G3-acceptance.md), [live](../evidence/20261201-G3-live-smoke.md) | catalogo, tassonomia, curatela, proposte, condivisione contributi, relink, merge, admin AI; smoke UI 375 px chiaro/scuro 12/12. Aperti: «Ignora» suggerimento non persistito; form proposta senza GTIN/famiglia/override | 2026-12-01 | sonnet/medium richiesto; effettivo Unknown |
| [T27](tasks/M4.md#t27) | M4 | DONE | M4-T27 | T26 | [handoff](../handoffs/20261201-T27-pricing.md) | motore puro `price-norm-v1` (basi NetMass/DrainedMass/Volume/Item/Pack, promo/personale, multipack, peso variabile); mapping da righe/formati e persistenza in T28 | 2026-12-01 | sonnet/medium richiesto; effettivo Unknown |
| [T28](tasks/M4.md#t28) | M4 | DONE | Rec-T28 | T16,T24,T27 | [codex](../handoffs/20261201-T28-codex.md), [recovery](../handoffs/20261201-T28-recovery.md) | merge con `8a75e3a` in `0b16eef`, FF su dev `f8981ed`; catena T30Nutrition→T28Market (Combined duplicato scartato), update da DB nuovo e da T30 exit 0, nessuna pending model change; OpenAPI/client rigenerati; 317/317. Backfill `price-rule-v1` provato solo su schema vuoto | 2026-12-01 | sonnet/high |
| [T29](tasks/M4.md#t29) | M4 | REVIEW | Rec-T29 | T28 | [recovery](../handoffs/20261201-T29-recovery.md) | **integrato** su `origin/dev` (`a97d928`); 321/321, build/lint/api:check OK; test G4 privacy/opt-in/revoca/no-duplicati. **In verifica**: smoke UI 375 px chiaro/scuro di spesa, storico prezzi, mercato | 2026-12-01 | sonnet/medium |
| [T30](tasks/M5.md#t30) | M5 | DONE | M5-T30 | T26 | [handoff](../handoffs/20261201-T30-nutrition.md) | merge con 287/287: profili globali versionati multi-base, cattura privata manuale, validatore (qualificatori, sale≠sodio, null≠0), proposta/approvazione/revoca come T24. Limiti: trigger immutabilità solo UPDATE/DELETE (INSERT figli su Verified non bloccato), sospensione non riapre versione precedente, Down migrazione non eseguito | 2026-12-01 | sonnet/medium richiesto; effettivo Unknown |
| [T31](tasks/M5.md#t31) | M5 | DONE | Rec-T31 | T12,T30 | [recovery](../handoffs/20261201-T31-recovery.md), [G5 live](../evidence/20261201-G5-live-smoke.md) | integrato (`565691a`, catena T30→T28→T31, upgrade da nuovo/T30/T28/fuori ordine OK). Smoke live Qwen 3.5/Sparky su 6 foto reali: 35/35 valori, basi 100 g/100 g sgocciolato corrette, pesi netto/sgocciolato 3/3, tonno 3 foto in 1 chiamata; fix ℮ `833b038` e dedup pesi `00fab86` dallo smoke; 329/329 | 2026-12-01 | sonnet/high |
| [T32](tasks/M5.md#t32) | M5 | DONE | Rec-T32 | T30,T31 | [manuale](../handoffs/20261201-T32-nutrition-ui.md), [foto](../handoffs/20261201-T32-photo.md), [G5 live](../evidence/20261201-G5-live-smoke.md) | integrato (`8f0811b`); typecheck/lint/build/api:check OK; live: layout 375/1280 chiaro/scuro, immagini solo owner, consenso, curatela, lettura globale peer senza riferimenti foto, revoca. Annulla lettura live non provato (coperto da test fence/discard T31) | 2026-12-01 | sonnet/medium |
| [T33](tasks/M6.md#t33) | M6 | TODO | — | T29,T32 | — | prerequisiti di milestone/task | — | — |
| [T34](tasks/M6.md#t34) | M6 | TODO | — | T29,T32 | — | prerequisiti di milestone/task | — | — |
| [T35](tasks/M6.md#t35) | M6 | TODO | — | T29,T32,T03 | — | prerequisiti di milestone/task | — | — |
| [T36](tasks/M6.md#t36) | M6 | TODO | — | T33,T34,T35 | — | prerequisiti di milestone/task | — | — |

## Gate
| Gate | Stato | Evidenze/decisione |
|---|---|---|
| G0a | PASS | [Decisione e review](../handoffs/20261129-1743Z-M0-coordinator.md) |
| G0b | PASS | [Inferenza reale strict e bounding box](../evidence/20261130-T02-T18-bbox.md). T18 verifica il contratto completo. |
| G1 | PASS | [CI ee7ef44](https://github.com/babbubba/bBasket/actions/runs/46373349102) e [smoke HTTPS](../evidence/T11-compose.md). |
| G2 | PASS | [T18 live](../evidence/20261201-T18-live-two-stage.md): foto reale → estrazione → revisione PWA desktop/mobile → correzione → conferma → ledger Reconciled → storico; duplicato deciso; retry/idempotenza e fake/manuale da test e smoke. |
| G3 | PASS | A→B automatico autenticato ([G3 acceptance](../evidence/20261201-G3-acceptance.md)) + smoke live R1/R3, admin modelli, UI 375 px chiaro/scuro ([live](../evidence/20261201-G3-live-smoke.md)); nessun prezzo di mercato pubblicato (fonti pending). |
| G4 | PENDING | — |
| G5 | PASS | T30–T32 DONE. [Smoke live](../evidence/20261201-G5-live-smoke.md) su 4 etichette reali (6 foto, tonno multipagina) con NutritionExtractor Qwen 3.5: valori, basi, pesi ed evidenze corretti; immagini private, B legge il profilo approvato senza accesso alle immagini, revoca. Porzione/tracce/«meno di», percorso manuale senza job e versioning da test automatici (le etichette reali non li stampano). |
| G6 | PENDING | — |

## Active sessions and locks
| Session ID | Task | Owner | Branch/worktree | Claimed UTC | Owned paths/contracts | Handoff target | Requested model/effort | Actual model/effort |
|---|---|---|---|---|---|---|---|---|
| Coord-G4G5 | T29,T31,T32 | coordinatore Claude | `dev` | 2026-12-01 | smoke live G4/G5 (stack privato, foto fuori repo) | `docs/handoffs/LATEST.md` | opus | opus |

Lock T28/T29/T31/T32 dei subagenti rilasciati: tutto il loro lavoro è raggiungibile da `dev`. Checkpoint di recupero del lavoro non committato Codex conservati fino a chiusura G4/G5: `refs/checkpoints/recovery-20261201/{t28-merge-wip,t29-wip,t32-wip,dev-docs-wip}` (solo locali).

## Blockers/decisions
- 2026-12-01 approvazione utente: chiusura T18/G2 e architettura LFM (trascrizione e layout) + Qwen (interpretazione per riferimenti) + .NET (ricostruzione e validazione deterministiche). Decisioni T19 approvate: entità globali create solo da curatori; proposte degli utenti ordinari in T24; match indirizzi esatto. Futuro (non Slice 01 bloccante): normalizzazione generica delle abbreviazioni italiane negli indirizzi e candidati pg_trgm, mai assegnazione automatica se ambigua. T18 non si riapre; nessun nuovo benchmark OCR senza regressioni concrete.
- Vincoli attivi: eventi economici scartati per riferimenti invalidi → anomalie consultabili, mai perdita silenziosa (X1); budget chiamate AI coerente con la segmentazione, con limiti e timeout (X1); idempotenza scritture catalogo in T24.
- Strategia agentica 2026-12-01: coordinatore Opus (architettura, packet, review, integrazione); implementazione delegata a Sonnet/Haiku con effort esplicito; max 3 subagenti concorrenti.
- G3 (accettazione automatica): scenario A→B HTTP con estrazione e specialisti fake, job/resolver/classifier reali, PASS 2/2 ([evidenza](../evidence/20261201-G3-acceptance.md)); bug reale corretto: l'alias creato da `from-line` includeva l'importo stampato. Mancano: smoke live di regressione prompt v3 (R1/R3 di T18), UI T26.2 e smoke UI.
- Decisione G3 (coordinatore): la revisione di configurazione AI fissa il modello per specialista; la versione del contratto (prompt/schema) segue il codice distribuito e resta registrata per run. Motivo: le versioni precedenti dei prompt non esistono nel codice dopo un deploy; il blocco produceva solo `InvalidInput`.
- Decisione G3 (coordinatore): l'assembler ricostruisce l'importo di articoli/sconti dall'unico importo non usato stampato nelle righe citate quando il token indicato appartiene a un'altra riga (warning `AmountFromCitedFragment`), e allarga l'evidenza alla riga adiacente o sulla stessa riga visiva non citata da altri. Nessun importo inventato; casi non univoci restano anomalie. Il replay su prompt v3/v4 è in [handoff](../handoffs/20261201-R3-interpret-regression.md).
- Regola per modifiche future al prompt di interpretazione: verificare con replay i token di importo degli articoli prima del merge.
- Debito di test (non bloccante): `CatalogProposalTests.Curator_proposes...` assume che tutte le proposte del workspace `CuratorMember` abbiano `payload.name` (dipendenza dall'ordine); da isolare quando opportuno.
- Test dipendente da DB fresco: RISOLTO. Il fixture `IdentityDatabase` crea per ogni esecuzione un database derivato con suffisso casuale, lo migra e lo elimina in chiusura (85/85 due volte consecutive sullo stesso server, nessun DB residuo).
- BASELINE-34: decisioni funzionali consolidate, [registro](../reviews/BASELINE-3.4.md); prompt ricevuto; procedere secondo gate.
- M0: G0b chiuso con prova reale di capability. T18 richiede il percorso PWA live e verifica del contratto applicativo. Android nativo richiesto in M6/G6.
- T18/G2: pipeline a due stadi (LFM layout + Qwen riferimenti + ricostruzione .NET) promossa e provata live; T18 DONE, G2 PASS. Limiti in [evidenza](../evidence/20261201-T18-live-two-stage.md).

## Assignment metadata
[Routing T01–T36](AGENT-ROUTING.md) gives recommendations, not live assignments. Before spawn record requested model/effort, role, reason, lock and session; update actual ID/effort once exposed, Unknown if not exposed. Subtask IDs Txx.n in packet/handoff and active sessions, parent DONE only after all required acceptance. Escalations and token/credit metrics (if exposed) in linked handoffs; no invented metrics.
