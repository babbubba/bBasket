# Handoff GEO-INT-plan / GEO-INT + G1/G2 / subagente architetto

- Timestamp UTC: 2026-12-09
- Parent session ID / task packet path: sessione del coordinatore; il task packet è il prompt (nessun file)
- Handoff file destination and transfer to coordinator: `docs/handoffs/20261209-GEO-INT-plan.md` nel worktree `integration-geo-safe`, non committato
- Active lock paths / claimed UTC: nessuno; worktree temporanei rimossi a fine lavoro
- Autore/role: subagente, architetto indipendente (sola analisi e sonde)
- Requested / actual model ID and effort: claude-opus-5-5; effort non esposto
- Escalation / delegation count: nessuna / 0
- Usage metrics: NOT AVAILABLE
- Branch/worktree:
  - `integration-geo-safe`, HEAD 700a1e6 (contenuto = `origin/dev` cc17bd2);
  - worktree staccati temporanei `plan-geo-wip` (cc17bd2 + revert e75d517 → 590a2f0 + cherry-pick b43500a → 0b395a2, solo locali) e `plan-geo-rule` (cc17bd2 + patch di sola sonda), entrambi rimossi.
- Assigned task, R IDs, gate, owner: piano GEO-INT (R1, R2, R3, W1, F2b, N1, N2) + completamento G1/G2 (B1–B4, S1–S7, 8 test); owner coordinatore
- Stato proposto: REVIEW (il piano richiede le decisioni Q1–Q3)
- Handoff precedenti consultati: GEO-NEXT-PLAN, review 2026-12-07 / 2026-12-08 (integrità) / 2026-12-08 (G4c)
- Spec/ADR consultate: AGENTS.md, ADR-37 (sezione in `docs/adr/DECISIONS.md`)

## Scope e risultato

Obiettivo: progettare il lavoro e verificare le ipotesi con sonde, senza codice di prodotto, commit o push. Fatto:
- verifica del WIP (mai eseguita prima);
- cause radice con file:riga;
- prototipo misurato delle regole minime su `dev`;
- piano a pacchetti in [GEO-INT-PLAN](../execution/GEO-INT-PLAN.md).

| Criterio | Esito | Prova |
|---|---|---|
| Sonde registrate (incluso E7c) sul WIP | PASS (eseguite) | `docs/reviews/20261209-GEO-INT-wip-probes/out-recorded-wip.txt`, `summary-recorded-wip.txt` |
| Matrice da 60 casi sul WIP | PASS (eseguita) | `out-geo-wip.txt`, `compare-geo.txt` |
| Cause radice R3/R1/R2 con file:riga | PASS | piano §2 |
| Regola minima su dev e perdita di Verified misurata | PASS (prototipo di sonda) | `prototype-rule.diff.txt`, `out-geo-rule-*.txt`, piano §3.2 |
| Decisione sul WIP | PASS | piano §1, §6 |
| Piano a pacchetti con ownership/ordine | PASS | piano §5 |

## Modifiche

Nessuna modifica al codice di prodotto in alcun branch condiviso. File nuovi, non committati, in `integration-geo-safe`:
- `docs/execution/GEO-INT-PLAN.md`;
- `docs/handoffs/20261209-GEO-INT-plan.md`;
- `docs/reviews/20261209-GEO-INT-wip-probes/`:
  - `out-recorded-{wip,rule,rule-multi,rule-run}.txt`;
  - `out-geo-{wip,rule,rule-nodelim,rule-multi,rule-run}.txt`;
  - `compare-geo.txt`;
  - `summary-recorded-*.txt`;
  - `prototype-rule.diff.txt`;
  - `summ.py.txt`, `cmp.py.txt`.

Le varianti del prototipo:
- `rule`: inclinazione + delimitazione v1 anche sulle righe singole, senza R2;
- `rule-nodelim`: solo inclinazione;
- `rule-multi`: inclinazione + delimitazione multi-riga + R2;
- `rule-run`: `rule-multi` + regola di sequenza per le righe singole.

Tutti i dati sono sintetici; nessun dato personale.

## Test ed evidenze

Variabili comuni: `PATH=$HOME/.dotnet:$PATH`; `BBASKET_TEST_POSTGRES` sul container usa e getta `bbasket-plan-pg` (postgres:18.7, porta casuale su 127.0.0.1).

| Comando/ID test | Ambiente | Exit | Esito | Evidenza |
|---|---|---|---|---|
| `git worktree add --detach plan-geo-wip origin/dev`; `git revert --no-edit e75d517`; `git cherry-pick b43500a` | cc17bd2 | 0 | revert e cherry-pick puliti | — |
| `dotnet build tests/bBasket.Api.Tests` (WIP + sonde) | Debug | 0 | 0 avvisi, 0 errori | — |
| `timeout 600 dotnet test … --filter FullyQualifiedName~IntegrityProbe.RecordedCasesProbe` | WIP | 0 | 36/36 eseguiti; E7c 0 `Verified`, B4/S4 presenti | `out-recorded-wip.txt` |
| `timeout 1500 dotnet test … --filter …GeoProbeTests` | WIP | 0 | 60/60; FV 0; V 484/484 | `out-geo-wip.txt` |
| `timeout 1200 dotnet test … --filter "(Extraction\|Imaging\|ReceiptBoxRefiner\|ReceiptSpatial\|ReceiptTranscription)&!IntegrityProbe"` | WIP | 1 | 8 falliti su 616 (i noti) | piano §3.3 |
| idem | prototipo (varianti multi e run) | 0 / 0 | 542/542 | piano §3.3 |
| `RecordedCasesProbe` senza F2b (4 varianti) | prototipo | 0 | vedi piano §3.1 | `out-recorded-rule*.txt` |
| `GeoProbeTests` (5 varianti, `PROBE_RULE_*`) | prototipo | 0 | vedi piano §3.2 | `out-geo-rule*.txt` |

Non eseguito:
- F2b sul prototipo, perché il prototipo non tocca quel percorso;
- suite completa e smoke Compose (fuori ambito: nessun codice di prodotto);
- sonde su dev, baseline e 201b5f6, perché erano già consolidate e sono stati usati gli output salvati.

Le prove usano un trascrittore finto e un interprete oracolo, nessuna chiamata AI. "Superato" di xUnit non è una prova: il giudizio è dato sugli output.

## Blocchi/rischi

- Decisioni richieste al committente: Q1 (abbandono di G1/G2 e destino del branch `feature/geo-rows-fix`), Q2 (`spatial-v3` se A0 lo dimostra), Q3 (PR).
- Rischi principali:
  - PA da solo peggiora i duplicati sul derivato inclinato con rumore: va unito dopo o insieme a PB;
  - la regola di sequenza per le righe singole, nella forma ingenua, è fragile per l'inchiostro non testuale;
  - R1 con box `Detected` non è sondato.
- Container e worktree temporanei rimossi: `bbasket-plan-pg`, `plan-geo-wip`, `plan-geo-rule`. Non toccati: i container `bbasket_dev-*`, `rmc-*`, `portainer`, `bbasket-test-pg` e il worktree `geo-int-tests`.

## Ripresa

Prossimo passo atomico: il coordinatore porta Q1–Q3 al committente, poi assegna PA (Sol high) in parallelo al completamento di P0, rispettando il massimo di 2 compilazioni.

Non rifare:
- le sonde sul WIP: decisione presa, output salvati;
- le sonde su dev, baseline e 201b5f6.

Checklist:
- [x] diff rivisto (solo documenti e output)
- [x] test registrati
- [x] nessun segreto
- [x] handoff salvato
- [ ] coordinatore notificato (tramite il report finale)
