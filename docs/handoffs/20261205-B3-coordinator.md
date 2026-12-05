# Handoff 20261205 / B3 consolidamento beta.3 / coordinatore

- Timestamp UTC: 2026-12-05
- Parent session ID / task packet path: sessione Claude Code locale «OpenRouter data policy configurazione» (coordinatore); mandato del committente del 2026-12-05 (consolidamento OR11 + EV, preparazione `v0.1.0-beta.3`) e sua nota di coordinamento successiva
- Handoff file destination and transfer to coordinator (source + canonical path): `docs/handoffs/20261205-B3-coordinator.md`
- Active lock paths / claimed UTC: nessuno (worktree `bBasket-b3`, `bBasket-b3a`, `bBasket-b3ui` da rimuovere a chiusura)
- Autore/role: coordinatore; esecuzione delegata a due subagenti (UI, audit) con ownership distinta
- Requested / actual model ID and effort: Unknown / claude-sonnet-5-5 (coordinatore); subagenti stesso modello, effort Unknown
- Escalation / delegation count: nessuna / 2 (EV07 UI; audit conferme)
- Usage metrics: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD: `feature/beta3-consolidation` da `origin/dev` `5af4350`; merge di `feature/ev06c-final-matrix`, `feature/b3-attest-audit`, `feature/b3-ev07-ui`
- Assigned task, R IDs, gate, owner: EV07, EV06c, audit conferme (ATT), verifica pannello ZDR, consolidamento; gate OR-G2/G3/G4 restano BLOCKED
- Stato proposto: REVIEW (integrabile; live e perdite di importo = sessione Opus parallela)
- Handoff precedenti consultati: OR11, OR11-fix, EV-INT, EV-INT-fix, EV06b, EV06c, EVR1/EVR2
- Spec/ADR: ADR-35, ADR-36 (nuova sezione «Audit delle conferme manuali degli importi»)

## Scope e risultato
Su indicazione del committente il perimetro è stato ristretto: **non eseguiti qui** i test live OpenRouter/Sparky, l'analisi delle perdite di importo e la rivalutazione del caso ambiguo di ADR-36 (due righe articolo complete citate insieme): appartengono alla sessione Opus parallela («Docker testing con OpenRouter e store»), che lavora in `bBasket-evidence`/`bBasket-evR1`/`bBasket-devtest`. Budget OpenRouter unico: quello del `live-spend.json` (0,25 USD, speso ~0,0475 USD contati dal guard); da questa sessione nessuna chiamata a pagamento.

| Attività | Esito | Prova |
|---|---|---|
| EV06c matrice finale (nessun pending, meccanismo rimosso, invariante «una riga non assemblata esattamente non quadra il ledger») | PASS | [handoff](20261204-EV06c-final-matrix.md); 50 esperimenti attivi; suite completa verde |
| EV07 UI di revisione (etichette, badge, attestazione) | PASS (backend reale, su dati sintetici) | [handoff](20261205-EV07-review-ui.md); [evidenza](../evidence/20261205-B3-panel-ev07-audit.md) |
| Audit persistente delle conferme manuali | PASS | [handoff](20261205-ATT-audit.md); tabella `receipt_amount_attestation_audit`; ADR-36 |
| Pannello OpenRouter/ZDR, persistenza, policy nel ledger, errori | PASS entro i limiti dichiarati | [evidenza](../evidence/20261205-B3-panel-ev07-audit.md) (Chrome reale su stack isolato) |
| Consolidamento e regressione | PASS | tabella test |
| Preparazione beta.3 (runbook e README, nessun tag) | PREPARATA | `deploy/release/README.md`, `RUNBOOK-aggiornamento.md` (sezione beta.2 → beta.3) |

## Acquisizione della sessione Opus
Su richiesta della sessione «Docker testing con OpenRouter e store» (messaggio del 2026-12-05) è stato unito `fix/receipt-evidence-amounts` `76e1949` (non pubblicato, letto dal repository condiviso): commit `70efd25`, `39759bd`/`ddc399b`, `89872e3`, `b3f71b1`/`76e1949`. Tocca `ReceiptReferenceAssembler.cs`, `ReceiptSpatialRules.cs`, `AiTypes.cs` (costante additiva `LabelFromVisualRow`), test `ReceiptAmountIntegrityRound3/4/5Tests`, ADR-36 e handoff di review; nessuna migrazione, nessun cambio OpenAPI. Letto il diff di produzione: solo struttura, posizione, ordine di stampa e somme dichiarate dall'interprete, nessuna regola per insegna né vocabolario; nessun identificativo reale dello scontrino nel diff (scansione). Unico conflitto: `docs/adr/DECISIONS.md` (paragrafo «Calibrazione» modificato da loro, sezione «Audit delle conferme» aggiunta da me): mantenuti entrambi. **Verificato da me:** suite completa del codice unito 1166/1166, 0 ignorati. **Dichiarato da loro, non rieseguito da me:** suite 1005/0/1 sul loro branch, review economica finale APPROVE, replay offline delle due risposte reali (qwen3-vl Reconciled 9/9 Verified e totale verificato; qwen3.6 9/9 Verified con `PaymentMismatch` per un pagamento contato due volte dall'interprete). Il caso ambiguo di ADR-36 non è stato rivalutato (rischio accettato invariato nell'ADR); i test live su stack con Sparky/OpenRouter non risultano eseguiti.

## Decisioni
- **Migrazione per l'audit: necessaria.** `CatalogAuditEvent` è l'audit globale del catalogo («i workspace non vi sono mai registrati») e non può contenere dati di scontrini; `ReceiptLifecycleAudit` ha indice unico `(workspace, receipt, receiptVersion)`, check sull'azione senza valore adatto e un'attestazione avviene sulla bozza prima della revisione e può riguardare più righe. Tabella nuova su modello `receipt_duplicate_audit`. Il subagente ha aggiunto un trigger di immutabilità (riusa `personal.reject_snapshot_update()`, come gli altri audit): scostamento dalla richiesta «solo tabella + indici», accettato, eliminabile.
- **Collegamento alla revisione** più severo della richiesta: la riga è collegata solo se la riga pubblicata è ancora `Attested` (se il proprietario cambia l'importo dopo la conferma la riga diventa `Manual` e il collegamento non c'è).
- **Nessun endpoint di lettura** dell'audit (fuori perimetro): consultazione solo SQL.
- **Conferme precedenti** alla migrazione: solo evento di log 3601, nessun backfill (nella beta.2 la conferma non aveva interfaccia).

## Test ed evidenze
| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| `dotnet test tests/bBasket.Api.Tests` (completa) sul branch di consolidamento | SDK 10.0.403 locale (pin 10.0.404 aggirato in locale, non committato), PostgreSQL 18.7 in container privato, `-p:NoWarn=NU1507` | 0 | PASS | 1148/1148, 0 ignorati |
| `npm run typecheck`, `lint` (con `routes:check`), `api:check`, `build` | node 26.13 | 0/0/0/0 | PASS | — |
| Stack reale isolato (provider Fake, account sintetico), upgrade in place alle immagini finali | Docker Desktop, immagini `b3final` | 0 | PASS | migrazioni fino a `AttestationAudit` su DB con righe, intatte |
| Pannello ZDR + dashboard consumi + EV07/audit end-to-end in Chrome reale | Playwright, Chrome stabile | 0/0/0 | PASS | 14 + 8 + 9 passi, vedi evidenza |
| Test live OpenRouter/Sparky, nove importi, totale 14,82, pagamento 4,82, buono 10, caso ambiguo ADR-36 | — | — | **NOT RUN qui** | sessione Opus |

## Blocchi/rischi
- Le correzioni della sessione Opus sono acquisite (sezione sopra); restano da riportare i suoi test live su stack, se verranno eseguiti. Se aggiungerà migrazioni, deve rigenerarle dopo `AttestationAudit` (ultima su dev).
- Il pannello Specialisti non è stato provato in browser con un catalogo reale (serve chiave); la visualizzazione dell'errore di job `NoCompliantEndpoint` sullo scontrino non è stata provata in browser.
- Credenziali: i subagenti hanno spinto i branch con un token `babbubba` fornito a una singola riga di comando (`gh auth token --user babbubba`), perché l'account `gh` attivo è un altro; nulla è stato cambiato nella configurazione globale di `gh` o git.
- Esistono ancora molti worktree EV/OR e immagini/volumi Docker di prova; la pulizia (richiesta) va fatta solo dopo l'acquisizione dei risultati Opus perché alcuni worktree/dati sono suoi.

## Ripresa
1) Acquisire branch/SHA dalla sessione Opus e rieseguire la regressione sul codice unito; 2) CI verde su `dev`; 3) tag `v0.1.0-beta.3` solo con l'ok del committente (workflow Release su tag `v*`); 4) aggiornamento dell'ambiente personale: conservativo con `Update-BBasket.ps1` come da runbook (backup automatico, rollback), non eseguito. Da non rifare: EV06c, EV07, audit, pannello. Checklist: diff reviewed, tests recorded, secrets excluded, handoff persisted.
