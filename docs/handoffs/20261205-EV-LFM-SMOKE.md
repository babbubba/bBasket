# Handoff ev-lfm-smoke / EV-LFM-SMOKE / subagent

- Timestamp UTC: 2026-12-05
- Parent session ID / task packet path: coordinatore bBasket (prompt operativo, release v0.1.0-beta.3)
- Handoff file destination and transfer to coordinator (source + canonical path): `docs/handoffs/20261205-EV-LFM-SMOKE.md` nel worktree `bBasket-smoke` (non committato); il coordinatore copia/integra
- Active lock paths / claimed UTC: nessuno
- Autore/role (coordinator/subagent): subagent
- Requested / actual model ID and effort (Unknown if not exposed), profile, routing reason: Unknown / claude-sonnet-5-5
- Escalation (prior attempts, cause, next model) / delegation count: nessuna / 0
- Usage metrics if exposed: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD (or uncommitted diff): `bBasket-smoke` detached `origin/dev` 7d8f2c3; HEAD invariato; diff non committato (vedi Modifiche)
- Assigned task, R IDs, gate, owner: EV-LFM-SMOKE, smoke di non regressione LFM su Sparky per v0.1.0-beta.3; nessun gate
- Stato proposto (DONE candidate / REVIEW / BLOCKED / INCOMPLETE): DONE candidate (nessuna regressione rilevata; limiti in evidenza)
- Handoff precedenti consultati: OR-sparky, OR-sparky-2
- Spec/ADR e versione consultate: ADR-36 (spatial-v2, eligibility-v2), ADR-34 come procedura

## Scope e risultato
- Smoke live su Sparky con LFM2.5-VL-3B-GGUF (ReceiptTranscriber) + Qwen3.5-35B-A3B-GGUF (altri 4 specialisti), 4 scontrini sintetici (ev1 semplice, ev2 multi-riga + a peso, ev3 totale distante con buono + carta, ev3b come ev3 con valuta). Nessun OpenRouter.
- Esiti: ev1 PASS (storico fallito solo per selettore obsoleto, poi corretto), ev2 PASS, ev3 non conclusivo (fixture senza valuta: `MissingCurrency`, rifiuto di conferma corretto), ev3b PASS. Estrazione 49-94 s, ledger 20 righe tutte Sparky/Validated, 0 errori browser, 0 importi persi o spostati.
- Verdetto: nessuna regressione funzionale rispetto alla baseline OR-sparky-2. Differenza attesa da ADR-36: avvisi `TileReadDisagreement`/`AmountAssociationUnverified` e `IncompleteCoverage` (Review) sistematici; righe 4-5 delle righe semplici e riga a peso `Unverified`, multi-riga `Verified`.
- Non coperto: gating prezzi per associazione `Unverified` (tutte le fonti `PendingIdentity/VerifiedIdentityRequired` per mancanza di identità prodotto), nutrizione, mobile.
- Pulizia: `docker compose down --volumes --remove-orphans` per lo stack, immagini `bbasket-evlfm-*` rimosse, rete residua del primo tentativo fallito rimossa, copia del profilo Sparky e cartelle segreti cancellate; nessun container/volume/rete/immagine `evlfm` residuo.

## Modifiche
- `tests/smoke/live-sparky/receipt-live.mjs` (non committato): passo storico adeguato all'UI EV07 (`Torna agli scontrini`, navigazione a `/?vista=scontrini`), 2 occorrenze.
- `docs/evidence/20261205-EV-lfm-sparky-smoke.md`, questo handoff (non committati).
- Nessun codice produttivo; TASKBOARD/LATEST non toccati. Script di supporto (generatore immagini, admin, cattura) solo nella scratchpad della sessione, fuori dal repository.

## Test ed evidenze
| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| Start-LiveStack (copia, prefisso evlfm, 58481, 172.30.248.0/24) | Docker, Sparky reale | 0 (al terzo tentativo: 1 per percorso script errato, 2 per sottorete 172.30.252.0/24 occupata) | PASS | evidenza EV-lfm |
| API admin: 5 selezioni + test provider | stack isolato | 0 | PASS (5x200, test ok 142 ms) | idem |
| receipt-live.mjs --auto ev1 | idem | 1 | estrazione/conferma PASS, storico FAIL selettore (corretto) | idem |
| receipt-live.mjs --auto ev2 / ev3b | idem | 0 / 0 | PASS | idem |
| receipt-live.mjs --auto ev3 | idem | 1 | `MissingCurrency` (fixture), conferma non disponibile come atteso | idem |
| Query ledger e job | psql | 0 | 20 righe, 4 job Succeeded | idem |
| Suite unitarie | non eseguite | - | NOT RUN | solo smoke live |

## Blocchi/rischi
- Il poller di cattura non ha salvato la bozza pre-conferma di ev2 (stato associazione letto dalla revisione pubblicata).
- Da chiarire: `canConfirmNormally` false nell'istantanea del poller vs pulsante di conferma normale abilitato in UI.
- Più avvisi/righe `Unverified` sul percorso LFM rispetto alla baseline: decisione di prodotto se accettabile per beta.3.
- Per comandi lenti della macchina durante la sessione non ci sono stati blocchi reali.

## Ripresa
Se serve provare il gating prezzi `Unverified` vs `Verified`: creare prodotti verificati e punto vendita nello stack prima della conferma e riesaminare le fonti prezzo. Non rifare lo smoke base. Checklist: diff reviewed, tests recorded, secrets excluded (nessun endpoint/chiave), handoff persisted, coordinator notified.
