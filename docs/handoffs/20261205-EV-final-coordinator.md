# Handoff EV-FINAL / EVR3 + integrazione beta.3 / coordinator

- Timestamp UTC: 2026-12-05
- Parent session ID / task packet path: sessione Opus EV (coordinamento finale beta.3); [packet EV](20261203-EV-packet.md)
- Handoff file destination and transfer to coordinator (source + canonical path): `docs/handoffs/20261205-EV-final-coordinator.md` su `dev`
- Active lock paths / claimed UTC: nessuno (rilasciati)
- Autore/role (coordinator/subagent): coordinatore
- Requested / actual model ID and effort (Unknown if not exposed), profile, routing reason: coordinatore claude-opus-5-5; subagenti EVR3 (correzione rischi residui) e EV-LFM-SMOKE (smoke live Sparky) con modello ereditato, effort Unknown
- Escalation (prior attempts, cause, next model) / delegation count: nessuna escalation; 2 deleghe in questa fase
- Usage metrics if exposed: NOT AVAILABLE (nessuna inferenza a pagamento in questa fase)
- Branch/worktree, start HEAD, end HEAD (or uncommitted diff): `dev` da `7d8f2c3` (consolidamento Sonnet, CI verde) a merge di `fix/ev-residual-risks` `71f6bad` (`963d67f`) più documentazione
- Assigned task, R IDs, gate, owner: chiusura EV (ADR-36), rischi residui, integrazione beta.3, prerelease `v0.1.0-beta.3`
- Stato proposto (DONE candidate / REVIEW / BLOCKED / INCOMPLETE): DONE candidate per EV fase 1+2 su dati sintetici e replay reale; accettazione utente su scontrini reali dopo beta.3
- Handoff precedenti consultati: [EVR3](20261205-EVR3-residual-risks.md), [EV-LFM-SMOKE](20261205-EV-LFM-SMOKE.md), [review round 5](20261205-EV-review-round5.md), [B3 coordinatore](20261205-B3-coordinator.md), [EV-INT](20261204-EV-INT.md)
- Spec/ADR e versione consultate: ADR-35, ADR-36 (con nota EVR3 del 5 dicembre)

## Scope e risultato
Su indicazione del committente: correggere con il minimo intervento i due rischi residui, verificare la non regressione LFM su Sparky, integrare su `dev` preservando il lavoro di Sonnet (EV07, EV06c, audit attestazioni, verifica pannello ZDR: non ripetuti), una sola regressione consolidata, documentazione, prerelease dopo CI verde.

- Rischio A, due righe articolo complete con associazione ambigua: PASS. La riga resta `Unverified` (regola `DescribedAmountRow`) e non alimenta i prezzi condivisi fino a conferma del proprietario. Test in `ReceiptResidualRiskTests`.
- Rischio B, ultimo articolo assorbito come totale: PASS. Un'etichetta adottata dal solo box dell'importo vale solo con conferma dei pagamenti stampati dopo; senza conferma il totale non è verificato e la ricevuta è `NeedsReview`. L'articolo perso non è indicato per nome (accettato dal committente).
- Doppio pagamento contato dall'interprete (qwen3.6): intercettato dal ledger (`PaymentMismatch`), accettato per beta.3.
- Non regressione LFM su Sparky: PASS funzionale ([evidenza](../evidence/20261205-EV-lfm-sparky-smoke.md)). 3 scontrini sintetici su 3 riconciliati e confermati, nessun importo perso o fuori riga, durate 49-94 s (baseline 54-71 s; 94 s a freddo). Più attrito in revisione: avvisi `TileReadDisagreement`/`AmountAssociationUnverified` sistematici, righe nella sovrapposizione delle tile e riga a peso `Unverified`. È l'effetto previsto di ADR-36 (box Estimated → `Unverified`, D2), non un difetto: limite noto di beta.3. Lo smoke gira su `7d8f2c3`; EVR3 può solo aggiungere `Unverified` su righe descritte e le righe di dettaglio («2 x 0,60») iniziano con una cifra, quindi l'esito non cambia (coperto da test).

## Modifiche
- `71f6bad` fix(ev): `ReceiptReferenceAssembler` (regola `DescribedAmountRow`, conferma pagamenti per etichette adottate), test round 2/3 e spaziali aggiornati, `ReceiptResidualRiskTests` (6), ADR-36 nota EVR3, handoff EVR3.
- `963d67f` merge su `dev`.
- Smoke: `tests/smoke/live-sparky/receipt-live.mjs` allineato alla UI EV07 (pulsante «Torna agli scontrini», elenco in `/?vista=scontrini`).
- Nessuna migrazione, nessun cambio OpenAPI in questa fase.

## Test ed evidenze
| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| `dotnet test tests/bBasket.Api.Tests` con Postgres di test | Windows, SDK 10.0.403, Postgres 18 in Docker, `963d67f` | 0 | 1173 superati, 0 falliti, 0 ignorati | log locale |
| `dotnet ef migrations has-pending-model-changes` + `list` | Docker SDK 10.0.404, `963d67f` | 0 | nessuna modifica pendente; ordine `OrDataPolicy`, `EvAmountAssociation`, `EvExtractionDiagnostics`, `AttestationAudit` | log locale |
| Replay offline delle due risposte reali registrate dell'interprete | harness locale, `963d67f`, nessuna rete né chiave | 0 | qwen3-vl `Reconciled`, 9/9 `Verified` sulla propria riga, totale verificato; qwen3.6 9/9 `Verified`, `NeedsReview` per `PaymentMismatch`; identico al replay pre-EVR3 | dati privati fuori Git |
| Smoke live Sparky LFM + Qwen | stack isolato, `7d8f2c3`, immagini sintetiche | 0 | PASS funzionale (vedi sopra) | [evidenza](../evidence/20261205-EV-lfm-sparky-smoke.md) |
| CI GitHub su `dev` | GitHub Actions | — | da verificare dopo il push | — |

Non rieseguiti per istruzione: collaudo del pannello OpenRouter/ZDR e dell'audit delle attestazioni (Sonnet). Nessuna chiamata OpenRouter in questa fase.

## Blocchi/rischi
- Gating prezzi `eligibility-v2` sulle righe `Unverified` non dimostrato live (catalogo vuoto nello smoke); coperto dai test di integrazione PriceGating.
- Nello smoke `canConfirmNormally` del poller risultava false con pulsante abilitato in UI: probabile istante di cattura, non indagato.
- Limiti accettati di EVR3: vedi ADR-36.

## Ripresa
Dopo CI verde: `main` fast-forward a `dev`, tag `v0.1.0-beta.3`, prerelease con note in italiano; poi pulizia di container di test, diagnostica personale e worktree temporanei. Prossimo: collaudo utente su scontrini reali nell'ambiente personale. Checklist: diff reviewed, tests recorded, secrets excluded, handoff persisted.
