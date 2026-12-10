# Handoff GEO-INT-review / PF (review di PB + PA) / subagente revisore

- Timestamp UTC: 2026-12-10
- Parent session ID / task packet path: coordinatore GEO-INT. Packet nel messaggio del coordinatore; piano [GEO-INT-PLAN](../execution/GEO-INT-PLAN.md) §5 PF.
- Handoff file destination and transfer to coordinator: `docs/handoffs/20261210-GEO-INT-integrity-fix-review.md` sul branch `feature/geo-int-refiner`.
- Active lock paths / claimed UTC: nessuno.
- Autore/role: subagente revisore indipendente; non ha scritto il codice rivisto.
- Requested / actual model ID and effort: Unknown dal coordinatore / claude-opus-5-5, effort Unknown.
- Escalation / delegation count: nessuna / 0.
- Usage metrics: NOT AVAILABLE.
- Branch/worktree, start HEAD, end HEAD:
  - worktree `.claude/worktrees/geo-int-fix`, `feature/geo-int-refiner`;
  - start 3ca50b8;
  - end: il commit di questo handoff e del report, solo documenti.
- Assigned task, R IDs, gate, owner: review indipendente di integrità di PB (R2) e PA (R1, R3, S1–S3, F2b, A0); owner coordinatore GEO-INT.
- Stato proposto: REVIEW completata. Verdetto **REQUEST CHANGES** (M1, M2).
- Handoff precedenti consultati: 20261209-GEO-INT-fix; review 20261208-GEO-consolidated-amount-integrity.
- Spec/ADR consultate: ADR-36 (nota refine-v2), GEO-INT-PLAN §2, §4, §5.

## Scope e risultato

Obiettivo: cercare controesempi (`Verified` falsi, righe perse in silenzio, doppi conteggi) fuori dalla matrice dell'autore, confrontando sempre con `origin/dev`. Fuori scope:
- modifiche al codice di produzione e ai test;
- suite completa (la esegue la CI);
- foto reali e AI.

Report completo: [20261210-GEO-INT-integrity-fix-review](../reviews/20261210-GEO-INT-integrity-fix-review.md).

| Criterio | Esito |
|---|---|
| Nessun `Verified` falso nuovo | PASS: 20 → 0 su 488 esecuzioni di pipeline per albero |
| Niente peggiora rispetto a `dev` | **FAIL** (M1). Doppi conteggi e righe perse nuovi sul derivato con rumore ≥ 8 px, con colonna prezzi spostata di un passo e con righe identiche ripetute. Tutti segnalati (`UnresolvedOverlap`, `NeedsReview`). |
| R3/S3 chiusi | **Parziale** (M2): resta aperto se la riga lasciata libera è tagliata dal bordo dell'immagine; preesistente |
| R1 chiuso | PASS sull'inclinazione globale. Residuo R-B sulla pendenza locale con mediana ≈ 0; preesistente |
| Regole per insegna o fixture | PASS: nessuna |
| Test tolti da Skip discriminanti | PASS: 26 falliti sul codice di `dev` |
| Declassamento `Detected` al posto di `spatial-v3` | Confermato, con il limite della mediana (R-B) |
| Diagnostica senza testo, diff senza dati sensibili | PASS |
| Tempi e limiti | PASS F2b. Costo +0,6–1,7 s per tile grande (B2) |

## Modifiche

- `docs/reviews/20261210-GEO-INT-integrity-fix-review.md`: nuovo.
- `docs/handoffs/20261210-GEO-INT-integrity-fix-review.md`: nuovo.
- Nessun codice di produzione o di test modificato. Le sonde sono usa e getta, nello scratchpad, non committate.

## Test ed evidenze

| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| Test di HEAD (GeoMatrix, RecordedCases) sul codice di `origin/dev` | .NET 10.0.404, PostgreSQL 18.7 usa e getta | 1 | 26 falliti, 46 superati, 2 ignorati | report §2 |
| Filtri mirati su HEAD (GeoMatrix, RecordedCases, RefinerVeto, OverlapIdentity, BoxRefiner, TileMerge, Transcription) | idem | 0 | 147 superati, 0 falliti, 2 ignorati | report «Comandi» |
| Sonde `ReviewProbe` Matrix e Custom | `dev` e HEAD | 0 / 0 | 488 esecuzioni per albero | report §1, M1 |
| Sonde `ReviewProbe` RefinerLevel, Timing, merge con riga tagliata | `dev` e HEAD | 0 / 0 | M2, R-B, R-D, B1, B2 | report |
| Suite completa | — | — | NOT RUN | la esegue la CI sulla PR |

Tutte le prove usano un trascrittore finto e un interprete oracolo; nessuna prova è live.

## Blocchi/rischi

- **M1, da correggere prima della PR verso `dev`.** Registrazione dell'offset avviata dalle coppie a testo univoco, oppure identità di sovrapposizione sul box agganciato anche quando la promozione è respinta. Aggiungere `L-H2-jit8-a2.5` ed `L-H0-jit8-a2.5` (derivato) ai casi permanenti.
- **M2.** L'esenzione `Cut` in `RefinerVetoRule.Walk` vale solo se nessuna riga del layout reclama la riga tagliata. Aggiungere un test con colonna prezzi spostata di ±1 passo e riga tagliata letta.
- **Residui preesistenti.**
  - R-B: veto basato sulla mediana dell'angolo; proposta: il massimo |angolo di riga|.
  - R-D: merge dei tile con righe identiche e tile spostato di almeno metà box: duplicato o perdita silenziosi.
- **Rilievi bassi.**
  - B1: righe corte con angolo 0° falso.
  - B2: costo del rilevatore di righe per tile.
  - B3: `SharedColumn` senza test.
  - B4: perdite fail-closed di `Reconciled`.
- Container `bbasket-intreview-pg` e worktree temporanei rimossi.

## Ripresa

- **Prossimo passo:** il coordinatore decide.
  - Correzione di M1 (e M2) sullo stesso branch, poi una nuova verifica mirata con i casi indicati.
  - Oppure, se il committente accetta le regressioni segnalate, il verdetto diventa APPROVE WITH RESIDUALS, con M1 e M2 obbligatori prima di togliere la sospensione della pubblicazione.
- **Da non rifare:** la verifica dei test discriminanti e le sonde sull'inclinazione globale.
- Checklist:
  - diff rivisto;
  - test registrati;
  - nessun segreto;
  - handoff persistito;
  - TASKBOARD e LATEST non toccati.
