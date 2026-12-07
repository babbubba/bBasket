# Handoff 20261207-F1 / receipt-failure-ui / subagent

- Timestamp UTC: 2026-12-07
- Parent session ID / task packet path: coordinatore OR-reasoning-robustness, task packet nel prompt di F1 (nessun file)
- Handoff file destination and transfer to coordinator (source + canonical path): docs/handoffs/20261207-F1-receipt-failure-ui.md (worktree agent-a826eec73d629c958)
- Active lock paths / claimed UTC: nessuno
- Autore/role (coordinator/subagent): subagent F1 (frontend)
- Requested / actual model ID and effort (Unknown if not exposed), profile, routing reason: Unknown / Sonnet 5.5, effort non esposto
- Escalation (prior attempts, cause, next model) / delegation count: nessuna / 0
- Usage metrics if exposed: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD (or uncommitted diff): worktree-agent-a826eec73d629c958; il worktree partiva da 948cf78, riallineato con `git reset --hard 943919b` su albero pulito; end HEAD = commit di questo lavoro (`git log -1`)
- Assigned task, R IDs, gate, owner: stati distinti dell'estrazione fallita/incompleta, messaggi, anteprima reprocess, badge lista; owner F1
- Stato proposto: DONE candidate (verifica nel browser a carico del coordinatore)
- Handoff precedenti consultati: 20261207-B2-failure-states.md
- Spec/ADR e versione consultate: AGENTS.md (baseline 3.4)

## Scope e risultato

| Criterio | Esito | Prova |
|---|---|---|
| 1. Stati Completed / Incomplete / Failed distinti | PASS (codice) / browser NOT RUN | `failedView`, `incomplete`, `extractionFailed` in receipt-detail.ts; template |
| 2. Messaggi italiani per ogni errore job, warning segmento, `NoLinesExtracted` | PASS (codice) | `receipt-failure.ts` |
| 3. Anteprima nel dialogo «Rielabora immagini» | PASS (codice) / browser NOT RUN | template `#reprocessPreview` |
| 4. Badge fallito in lista | PASS (codice) | `home.ts` `receiptStatus` |
| 5. Accessibilita' di base | PASS (codice) / browser NOT RUN | `role="alert"`, `aria-live`, titoli con `tabindex=-1` |

Non fatto: test unitari (nel frontend non esiste infrastruttura di test, non e' stata inventata).

## Modifiche

- `src/frontend/src/app/receipts/receipt-failure.ts` (nuovo): testi per codice job, avvisi segmento (`Truncated`, `ReasoningBudgetExhausted`, `IncompleteCoverage`, `ExtractionFailed`) e `NoLinesExtracted`; riga tecnica (`failureDetail`); etichette ragionamento/budget; motivi di indisponibilita'.
- `receipt-detail.ts`: `failedView` = bozza `Failed` senza righe e non in inserimento manuale; `incomplete`/`extractionFailed` da `draft.extractionOutcome` (non dalla presenza di `/extraction`); `failureCode` = `extractionErrorCode` -> job -> `failure.failureCode`; `retryExtraction()` apre il dialogo reprocess; `enterManually()` attiva la modifica ordinaria e aggiunge una riga; `loadPreview()` chiama `previewReceiptReprocess` quando si apre il dialogo; `applyAction` non parte se `available` e' false. `IncompleteCoverage` non e' piu' filtrato dagli avvisi attivi; un avviso con lo stesso codice di una anomalia di conferma non si ripete. Rimossa da `labels` la voce `IncompleteCoverage` (ora vale il testo di `extractionWarningTexts`). Il blocco "job Failed" nelle anomalie usa `jobErrorText` (non piu' due soli testi).
- `receipt-detail.html`: badge testata «Estrazione non riuscita» (rosso); pannello a pagina intera con `role="alert"`: titolo, causa, dettaglio tecnico, azioni «Riprova l'estrazione» e «Inserisci le righe a mano»; banner `role="status"` per `Incomplete` («Lettura incompleta: controlla che non manchino righe») e, per esito `Failed` con righe inserite a mano, un avviso che l'estrazione automatica non e' riuscita; anteprima reprocess nel pannello azione.
- `receipt-detail.css`: stili con soli token del tema (chiaro/scuro), `overflow-wrap:anywhere`, azioni a capo.
- `src/app/home.ts` (lista scontrini): badge «Estrazione non riuscita» (tono `error`) quando `workingDraftStatus === 'Failed'`. Fuori da `receipts/*` ma e' il solo componente lista che mostra lo stato.

### Stati e messaggi

| Condizione | Mostrato |
|---|---|
| bozza `Failed`, 0 righe | pagina «Estrazione non riuscita» + causa + dettaglio + 2 azioni |
| `extractionOutcome=Incomplete` | revisione ordinaria + banner «Lettura incompleta: controlla che non manchino righe» + avviso `IncompleteCoverage` nelle anomalie |
| `Completed` | revisione normale |
| `Failed` dopo inserimento manuale | revisione ordinaria + avviso «L'estrazione automatica non e' riuscita» |
| issue `NoLinesExtracted` | «Nessuna riga estratta: aggiungi almeno una riga o riprova l'estrazione.» |
| job errorCode | `ReasoningBudgetExhausted`, `ExtractionTruncated`, `InvalidOutput`, `ProviderFailure`, `NoCompliantEndpoint`, `StageFailed`, `Transient`, `BudgetExceeded`, `DeadlineExpired`, `RecoveryMissing`, `TargetChanged`, `AuthorizationRevoked`: ciascuno con testo proprio; codice sconosciuto -> «L'estrazione automatica non e' riuscita. Riprova o inserisci le righe a mano.» |

Anteprima reprocess: revisione configurazione; per specialista nome, provider · modello, «Ragionamento: Disattivato | Effort x | Budget n token | Default del modello | non specificato (revisione precedente)», «Budget di generazione: n token | predefinito del contratto»; `sameAsLastFailed` -> avviso rosso; `available=false` -> motivo e pulsante disattivato; errore dell'anteprima -> avviso con «Riprova anteprima», avvio comunque consentito (scelta mia: l'anteprima e' informativa).

## Test ed evidenze

| Comando | Ambiente | Exit code | Esito |
|---|---|---|---|
| `npm ci` (node_modules assente nel worktree) | nvm node | 0 | PASS |
| `npm run lint` (eslint + routes:check) | src/frontend | 0 | PASS |
| `npm run typecheck` | src/frontend | 0 | PASS |
| `npm run build` | src/frontend | 0 | PASS |
| `npm run api:check` | src/frontend | 0 | PASS |

Browser e backend NON eseguiti (nessun backend disponibile).

## Da verificare nel browser (coordinatore, 1366px e 375px, tema chiaro e scuro)

1. Bozza `Failed` senza righe: pagina di fallimento, nessun overflow orizzontale a 375px (dettaglio tecnico lungo con modello a nome lungo), contrasto del bordo/badge rosso in scuro.
2. «Riprova l'estrazione»: il pannello azione si apre in fondo, scorre in vista e prende il focus sul titolo; anteprima caricata; avviso `sameAsLastFailed`; con `available=false` il pulsante «Esegui operazione» e' disattivo.
3. «Inserisci le righe a mano»: compare la scheda Articoli con una riga vuota; dopo il salvataggio (stato `NeedsReview`) la schermata e' la revisione normale con avviso «estrazione non riuscita».
4. Esito `Incomplete`: banner e avviso `IncompleteCoverage` visibili; conferma ancora possibile con attestazione.
5. Lista (home): badge rosso «Estrazione non riuscita» per `workingDraftStatus=Failed`, sia tabella desktop sia schede mobile.
6. Il menu azioni: «Rielabora immagini» per una bozza `Failed` mostra la stessa anteprima.

## Blocchi/rischi

- `failedView` richiede `lines.length == 0`; una bozza `Failed` che il server rende con righe (non atteso) mostrerebbe la revisione ordinaria.
- In inserimento manuale con zero righe un ricaricamento riporta alla pagina di fallimento (lo stato manuale e' solo lato client).
- Il dettaglio tecnico dipende dal ledger: con provider Fake o chiamata non dispatchata i campi sono null e la riga e' omessa.
- Testi dei codici `Transient`/`StageFailed` ecc. migliorati rispetto ai suggeriti di B2; il coordinatore puo' ritoccarli.
- `home.ts` modificato fuori da `receipts/*` (solo il tipo del tono e una riga nel badge).

## Ripresa

Prossimo passo: il coordinatore verifica sul demo distribuito (punti sopra) e integra. Non rifare: mappatura dei testi, anteprima. Checklist: diff reviewed, tests recorded, secrets excluded, handoff persisted, coordinator notified. Il coordinatore aggiorna board/LATEST; il subagente non li modifica.

## Fix review

- A11y: tolto `role="alert"` dalla sezione di fallimento (ora `role="status"` solo sul testo della causa); nell anteprima reprocess rimosso il contenitore `aria-live`, restano i ruoli interni.
- `IncompleteCoverage` come anomalia di conferma usa `issueLabel` (attestazione di copertura mancante), distinto dal testo di avviso di estrazione "Lettura incompleta".
- lint, typecheck, build, api:check: exit 0.
