# Handoff X4 / issue https://github.com/babbubba/bBasket/issues/1 / coordinatore (checkpoint di chiusura sessione 2026-12-02)

- Timestamp UTC: 2026-12-02 (sessione di chiusura; orario preciso non registrato)
- Parent session ID / task packet path: docs/handoffs/20261202-X4-packet.md
- Handoff file destination and transfer to coordinator (source + canonical path): scritto direttamente nel checkout principale `C:\source\repos\babbubba\bBasket`, percorso canonico `docs/handoffs/20261202-X4-coordinator.md`
- Active lock paths / claimed UTC: nessuno
- Autore/role (coordinator/subagent): coordinatore (sessione); file scritto da subagente haiku/low
- Requested / actual model ID and effort (Unknown if not exposed), profile, routing reason: coordinatore claude-opus-5-5 / medium; handoff scritto con haiku/low (lavoro documentale, nessun codice)
- Escalation (prior attempts, cause, next model) / delegation count: nessuna escalation; 1 delegazione (scrittura handoff)
- Usage metrics if exposed (input/cached/output/reasoning tokens, credits, compactions; distinguish parent vs children and avoid double counting); otherwise NOT AVAILABLE: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD (or uncommitted diff): branch `feature/x4-stores-prices` creato da origin/dev `36009fa` nel checkout principale (nessun worktree nuovo). Commit: `4f50db3`, `25c527b`, più commit di chiusura con TASKBOARD/LATEST/questo handoff. Pushato su origin, NON mergiato su dev.
- Assigned task, R IDs, gate, owner: issue #1 (X4); sottotask X4.01–X4.09; owner coordinatore
- Stato proposto (DONE candidate / REVIEW / BLOCKED / INCOMPLETE): INCOMPLETE
- Handoff precedenti consultati: docs/handoffs/20261202-X4.01-diagnosis.md, docs/handoffs/20261202-X4-packet.md, handoff B1 (non avviato)
- Spec/ADR e versione consultate: 20261202-X4-packet.md, decisioni 1–10

## Scope e risultato
Obiettivo: rendere utilizzabili insegne/negozi e prezzi osservati nel flusso scontrini di bBasket (issue #1).

Completato (fatti verificati):
- X4.01 DONE sul meccanismo di diagnosi (vedi handoff 20261202-X4.01-diagnosis.md).
- Branch e commit di documentazione creati e pushati; nessun codice produttivo modificato.

Incompleto / non tentato:
- X4.01 su dati reali (A01): NOT RUN. Il DB personale è stato reinstallato il 2026-12-02 15:22Z e contiene solo 2 scontrini.
- X4.02, X4.03, X4.04 (pacchetto B1): NOT STARTED; il subagente ha solo letto il codice.
- X4.05–X4.09: TODO.
- Nessun gate dichiarato.

Cause accertate (sintesi):
- Catalogo retailer vuoto, quindi StoreResolver restituisce UnknownChain.
- Non esiste un percorso utente per proporre insegna/negozio: le proposte riguardano solo il prodotto (enum ProposalTargetType in src/backend/bBasket.Infrastructure/Persistence/ProposalRecords.cs:6).
- Il gruppo ignoto in "La mia spesa" non usa il merchant stampato e non è navigabile.
- "Prezzi osservati" (/mercato) chiama solo /market/prices ed è catalog-first; i prezzi personali sono in /acquisti (/prices/personal).
- Righe senza prodotto/formato/quantità finiscono nelle fonti PendingIdentity/VerifiedIdentityRequired.
- Nessun difetto di proiezione; policy invariata.

Decisioni architetturali: vedi 20261202-X4-packet.md, decisioni 1–10 (sintesi: proposte retailer come estensione del flusso T24 con nuovi ProposalTargetType RetailChain/RetailerLegalEntity/Store; normalizzatore indirizzi versionato address-norm-v1 nel Domain; match automatico solo esatto verificato, pg_trgm solo per candidati con evidenze; relink store su pubblicati con anteprima e revisione non economica `store-relink` più rivalutazione PriceProjection; La mia spesa con fallback etichettato da snapshot; pagina prezzi con ambiti "I miei prezzi" / "Mercato condiviso"; endpoint di rivalutazione fonti owner; grafico SVG senza dipendenze). Pacchetti B1, B2, F1, F2, R, A con model/effort nella tabella del packet.

## Modifiche
- Commit: `4f50db3` docs(x4): packet, diagnosi X4.01, registrazione taskboard; `25c527b` docs(x4): handoff B1 (non avviato); commit di chiusura con TASKBOARD, LATEST e questo handoff.
- Nessun file di codice modificato.
- File locali dell'utente non tracciati/modificati, da NON committare: `.codex/config.toml`, riga identità in `AGENTS.md`, `AiUsageLedger.cs` (vuoto, in root).

## Test ed evidenze
| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| `dotnet build tests/bBasket.Api.Tests` (container `mcr.microsoft.com/dotnet/sdk:10.0.404`) | SDK 10.0.404 in container; host SDK 10.0.403 | 0 | PASS (verifica ambiente) | sessione 2026-12-02 |
| Test funzionali X4 | - | - | NOT RUN | nessun codice scritto |
| A01 su dati reali | DB personale reinstallato 2026-12-02 15:22Z | - | NOT RUN | 2 scontrini presenti |

Nessuna prova inventata. Test non eseguiti per assenza di codice da testare o per dati non rappresentativi.

## Blocchi/rischi
- A01 su dati originali non eseguibile: DB personale reinstallato, solo 2 scontrini. Backup utili per riprodurre i 5 scontrini su copia isolata in X4.09: in `%LOCALAPPDATA%\bBasket`, `pre-beta1-20261202T151924Z` e `personal-archive-20261202T152027Z`. Mai ripristinare sullo stack personale.
- SDK host 10.0.403 mentre `global.json` richiede 10.0.404 (rollForward latestPatch): build e test vanno eseguiti nel container, oppure l'SDK host va aggiornato.
- Stack personale `bbasket-personal` fermo come trovato; il solo postgres era stato avviato per la diagnosi read-only e poi rifermato.
- Container `bbasket-x4-test-pg` fermo, non rimosso (riavviabile con `docker start bbasket-x4-test-pg`).
- Helper di test (fuori repo, ricreabile): rete docker `bbasket-x4-net`, container postgres:18.7 con utente/db `x4` e password di test locale effimera, volume nuget `bbasket-x4-nuget`. Su PowerShell usare `--verbosity quiet` invece di `-v` come argomento dello script.
- dotnet-ef 10.0.15 è tool locale (`.config/dotnet-tools.json`).
- Frontend: Node sull'host; comandi `npm run api:generate|api:check|typecheck|lint|build` in `src/frontend`; export OpenAPI descritto in docs/handoffs/20261202-OR06b-openapi.md.
- Nessuna approvazione richiesta in questo checkpoint; merge su dev non autorizzato.

## Ripresa
Prossimo passo atomico: pacchetto B1 (modello sonnet, effort high) come da packet, in quest'ordine:
1. normalizzatore indirizzi `address-norm-v1` + test;
2. ProposalTargetType retailer, payload/approvazione/dedup, migrazione `X4Retailers`;
3. StoreResolver con candidati pg_trgm e evidenze;
4. relink store su pubblicati;
5. rigenerazione OpenAPI/client e typecheck.

Poi B2, poi F1 e F2 in parallelo, review R, accettazione A.

Dipendenze/gate: nessun gate dichiarato. Dati necessari non sensibili: nessuno oltre ai backup citati sopra.

Comandi di ripresa:
- `git fetch origin; git switch feature/x4-stores-prices; git pull --ff-only`
- leggere `docs/handoffs/LATEST.md`, poi questo handoff, poi il packet, poi l'handoff B1
- `docker start bbasket-x4-test-pg`

Cosa NON rifare: diagnosi X4.01 (già DONE sul meccanismo); non ripristinare backup sullo stack personale.

Checklist: diff reviewed (sì, solo documentazione); test registrati (sì); segreti esclusi (sì, nessun credenziale nel file); handoff persistito (sì); coordinatore notificato (sì). Il coordinatore aggiorna board e LATEST; il subagente non li modifica.
