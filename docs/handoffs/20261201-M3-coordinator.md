# Handoff M3-coordinator / T20–T26, X1, G3 / coordinator

- Timestamp UTC: 2026-12-01
- Parent session ID / task packet path: sessione coordinatore Claude Code; packet nei prompt dei subagenti (sintesi nei singoli handoff)
- Handoff file destination: `docs/handoffs/20261201-M3-coordinator.md` su `dev`
- Active lock paths / claimed UTC: nessuno; stack live isolato `bbasket-t18-live-27ff5f2c` ancora attivo in locale (vedi Ripresa)
- Autore/role: coordinatore
- Requested / actual model ID and effort: coordinatore `claude-opus-5-5` / effort Unknown. Subagenti richiesti: Sonnet medium (T20, T22, T23, T26.1, T26.2, G3 acceptance), Sonnet high (X1, T21, T24, T25, regressione R3); modello/effort effettivi non esposti dal runtime (Unknown). Nessun Haiku usato: i task erano di dominio o integrazione.
- Escalation / delegation count: 11 subagenti, nessuna escalation di modello. T26.2 interrotto per limite d'uso e ripreso nella stessa istanza.
- Usage metrics: token dei subagenti esposti solo in notifica, non sommati (NOT AVAILABLE come totale affidabile).
- Branch/worktree: `dev` (worktree `bBasket-dev`), start `fede305`, end vedi `git log` (checkpoint G3)
- Assigned task, R IDs, gate: M3 T20–T26 + X1 (follow-up T18 approvato), G3
- Stato proposto: DONE (G3 PASS)

## Scope e risultato
Completati e integrati in `dev`: T20 catalogo/tassonomia, X1 anomalie consultabili e budget per segmento, T21 alias e retrieval, T22 resolver, T23 classificatore, T24 proposte/curatela/relink/merge/idempotenza, T25 orchestrazione, T26 UI (catalogo, curatela, proposte, condivisione, admin AI). G3 PASS: [A→B automatico](../evidence/20261201-G3-acceptance.md) e [smoke live](../evidence/20261201-G3-live-smoke.md).
Direttive utente rispettate: anomalie per eventi scartati (X1), budget AI coerente con la segmentazione (X1/T25, tetto 28), idempotenza scritture catalogo (T24), test dipendente da DB fresco corretto (fixture con DB per esecuzione). T18 non riaperto; replay mirato solo per la regressione concreta di R3 (9 chiamate).

## Modifiche (coordinatore, oltre ai merge)
Fixture DB isolato; tetto budget 28; contratti `product-resolve-v2`/`merchandise-classify-v2`; validazione ID classificatore per elemento; allargamento evidenza e importo citato nell'assembler; pin AI = modello, contratto = codice; nginx route client; override `cross-spawn`; etichette warning PWA. Migrazioni M3: T19Retailers, T20CommercialCatalog, X1ExtractionAnomalies (rigenerata su T20), T21ReceiptAliases, T24CatalogProposals, T24CatalogRelink.

## Test ed evidenze
| Comando/ID test | Ambiente | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| suite backend `run-tests.ps1` | SDK 10.0.403 da %TEMP%, PostgreSQL 18.7 effimero, DB per esecuzione | 0 | 255/255 | questo handoff |
| `migrations has-pending-model-changes` | dotnet-ef 10.0.15 roll-forward | 0 | nessuna modifica | — |
| frontend `lint`, `typecheck`, `api:check`, `build`, `npm audit --audit-level=high` | Node 26.13 | 0 | PASS | — |
| CI dev `60516df` | GitHub Actions | success | PASS | run 46594732938 |
| smoke live R1/R3, admin, UI | stack isolato + Sparky | 0 | PASS | [live](../evidence/20261201-G3-live-smoke.md) |
Non eseguiti: A→B con vision live (coperto da test automatico), test UI automatici E2E, Android.

## Blocchi/rischi
- Ogni membro attivo del workspace può concedere autorizzazioni (nessun ruolo owner distinto, Slice 01).
- `UncoveredAmount` possibile su righe riepilogative a fondo scontrino (falso positivo in revisione).
- Variabilità del modello di interpretazione: modifiche al prompt richiedono replay sui token di importo.
- Debito: dipendenza d'ordine in `CatalogProposalTests`; «Ignora» suggerimento non persistito; anteprima relink non paginata.
- `global.json` richiede SDK 10.0.404, installato 10.0.403: build/test locali da %TEMP%.

## Ripresa
Prossimo: M4 (T27 motore prezzi normalizzati, poi T28, T29/G4) e M5 (T30 nutrizione, T31, T32/G5), indipendenti dopo G3. Stack live: teardown con `docker compose --project-name bbasket-t18-live-27ff5f2c down --volumes --remove-orphans` e cancellazione dei segreti nella scratchpad quando non serve più. Non rifare: replay R3, rigenerazione migrazioni M3.
Checklist: diff reviewed, tests recorded, secrets excluded, handoff persisted.
