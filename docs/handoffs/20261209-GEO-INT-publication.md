# Handoff GEO-INT-publication / analisi pubblicazione prezzi con R1–R3 aperti / subagent

- Timestamp UTC: 2026-12-09
- Parent session ID / task packet path: sessione coordinatore GEO (packet nel prompt, nessun file)
- Handoff file destination and transfer to coordinator (source + canonical path): `docs/handoffs/20261209-GEO-INT-publication.md` nel worktree `.claude/worktrees/integration-geo-safe`, non committato
- Active lock paths / claimed UTC: nessuno
- Autore/role (coordinator/subagent): subagente analista indipendente
- Requested / actual model ID and effort (Unknown if not exposed), profile, routing reason: richiesto non specificato / effettivo claude-opus-5-5, effort Unknown; analisi critica di pubblicazione e integrità
- Escalation (prior attempts, cause, next model) / delegation count: nessuna / 0
- Usage metrics if exposed: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD (or uncommitted diff):
  - `integration/geo-safe`, 700a1e6 → 700a1e6;
  - diff non committato: solo i file nuovi sotto;
  - worktree temporaneo `analysis-publication`, staccato a 700a1e6, creato e rimosso.
- Assigned task, R IDs, gate, owner: GEO-INT, analisi della pubblicazione dei prezzi con i residui R1/R2/R3 della review 2026-12-08; nessun gate; owner coordinatore
- Stato proposto (DONE candidate / REVIEW / BLOCKED / INCOMPLETE): REVIEW (analisi completa; decisione e implementazione al coordinatore e al committente)
- Handoff precedenti consultati: nessuno oltre alla review `docs/reviews/20261208-GEO-consolidated-amount-integrity.md`
- Spec/ADR e versione consultate: ADR-36 (`docs/adr/DECISIONS.md:105-132`), spec 01:41, spec 04:3, spec 07:20, `docs/runbooks/operations.md:25`

## Scope e risultato

**Obiettivo:** dove e quando un importo sbagliato (R1/R2/R3) arriva ai prezzi condivisi; come impedirlo oggi senza codice; modifica minima fail-closed; stato della demo; separazione fra geometria, integrità e pubblicabilità.

**Non-scope:** nessuna modifica a codice, configurazione o dati; nessuna correzione di R1–R3.

Rapporto: `docs/reviews/20261209-GEO-INT-price-publication.md`. Evidenze: `docs/reviews/20261209-GEO-INT-publication-probe/`.

| Punto richiesto | Esito | Prova |
|---|---|---|
| 1. Percorso e gate | PASS | Rapporto §1, file:riga |
| 2. R1/R2/R3, condizioni esatte | PASS | §2; sonda 4/4 e 3 test esistenti eseguiti |
| 3. Interruttore attuale e modifica minima | PASS | §3 (revoca opt-in; progetto `PricePublication:TrustExtractedAmounts`, nessuna migrazione) |
| 4. Stato della demo | PASS | §4, solo conteggi e flag |
| 5. Separazione dei tre concetti | PASS | §5, proposta e valutazione ADR |

Fatti chiave:
1. **Nessuna pubblicazione senza conferma umana dello scontrino.** La fiducia nell'importo, però, è la geometria (`Verified`), mai controllata dal proprietario.
2. **R1 "pareggiato" pubblica due prezzi sbagliati con il ledger `Reconciled`** (provato dalla sonda). R2 e R3 sono fermati dal totale, salvo coincidenze o un totale modificato.
3. **L'estrazione non valorizza mai l'unità di vendita**, quindi oggi serve l'intervento manuale su quantità e unità. È una barriera accidentale.
4. **Demo:**
   - opt-in prezzi attivo;
   - 0 osservazioni;
   - 9 fonti `PendingIdentity`, nate dall'unica conferma manuale (7 righe `Verified`, 2 `Manual`).

## Modifiche

- Nuovi file, non committati:
  - `docs/reviews/20261209-GEO-INT-price-publication.md`;
  - `docs/reviews/20261209-GEO-INT-publication-probe/PublicationProbeTests.cs.txt`;
  - `docs/reviews/20261209-GEO-INT-publication-probe/out-publication-probe.txt`;
  - questo handoff.
- Nessun codice, migrazione, API o configurazione modificati.
- La directory non tracciata `docs/reviews/20261209-GEO-INT-wip-probes/` era già presente, non è di questo task e non è stata toccata.

## Test ed evidenze

| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| `psql` READ ONLY via `docker exec bbasket_dev-postgres-1` (2 script, solo conteggi) | demo | 0, 0 | dati raccolti | rapporto §4 |
| `dotnet test tests/bBasket.Api.Tests/bBasket.Api.Tests.csproj --filter FullyQualifiedName~PublicationProbe` | worktree staccato 700a1e6, .NET 10 | 0 | 4/4 superati | `out-publication-probe.txt` |
| `… --no-build --filter FullyQualifiedName~MarketPriceTests.Opt_in_off_shares_nothing` | Postgres usa e getta postgres:18.7 | 0 | 1/1 | rapporto, sezione Comandi |
| `… --filter FullyQualifiedName~Discrepancy_requires_the_live_grant` | idem | 0 | 1/1 | idem |
| `… --filter FullyQualifiedName~A_conflict_line_stays_pending_review` | idem | 0 | 1/1 | idem |
| filtro combinato / `Name~` | idem | 0 / 0 | 2 test trovati / nessun test trovato (errore di filtro) | ripetuti singolarmente |

Test non eseguiti e motivo:
- end-to-end del pareggio R1 con il trascrittore finto: la catena è provata a pezzi;
- suite completa: non necessaria per un'analisi.

Nessuna AI, nessun servizio esterno; dati solo sintetici.

## Blocchi/rischi

Rischi:
- **Latente nella demo:** con l'opt-in attivo, le righe `Verified` pubblicano senza attestazione appena il proprietario completa identità, quantità e unità.
- **Riattivazione dell'opt-in dopo una revoca:** ripubblica in blocco lo storico idoneo, comprese le righe `Verified` confermate nel frattempo.
- **Barriera accidentale:** se l'estrazione comincerà a popolare l'unità di vendita, l'esposizione a R1–R3 aumenta subito.

Approvazioni richieste:
- **Interruttore della §3.2:** addendum ADR-36 con conferma esplicita del committente, perché sospende "nessun click per prezzo" della spec 01.
- **Tre assi della §5:** nuovo ADR.

Pulizia e ownership:
- nessun file occupato;
- container `bbasket-pubrev-pg` fermato e rimosso;
- worktree `analysis-publication` rimosso;
- `git worktree list` senza residui.

## Ripresa

Prossimo passo atomico, a cura del coordinatore e del committente:

1. Decidere se revocare subito l'opt-in "Prezzi osservati" nella demo (Impostazioni). È un'operazione utente: l'analista non l'ha eseguita.
2. Se si vuole collaudare il mercato con verifica manuale, assegnare l'implementazione della §3.2:
   - Sol, effort alto;
   - file e test elencati nel rapporto;
   - nessuna migrazione;
   - addendum ADR-36.
3. Aprire l'ADR per i tre assi (§5) solo dopo la decisione sul punto 2.

Cosa NON rifare: le misure di R1–R3 della review del 12-08 e lo stato della demo, salvo cambi di dati.

Checklist:
- diff reviewed: sì;
- tests recorded: sì;
- secrets excluded: sì (nessuna credenziale, endpoint privato o dato personale; solo conteggi);
- handoff persisted: sì;
- coordinator notified: tramite il report finale.
