# Handoff c8b02f08 / GEO recovery / coordinator

- Timestamp UTC: 2026-12-08
- Autore: coordinator (claude-sonnet-5-5); nessun subagente.
- Sessione ripresa: 7dffc30a «bBasket - Recap sviluppo e prossimi passi», ferma dal 2026-12-07 sul limite settimanale.
- Branch/HEAD di partenza: `dev` `201b5f6` (59 commit non pushati); worktree `feature/geo-rows-fix` con modifiche non committate.
- Stato proposto: DONE per il salvataggio su GitHub; REVIEW per GEO.

## Scope e risultato
Salvare su GitHub il lavoro locale, verificare sul codice le affermazioni del recap, ripianificare. Nessuna modifica funzionale a `dev`, nessun merge, nessun deploy, nessuna chiamata AI.

## Modifiche
- Pushati `feature/geo-checkpoint-20261208`, `feature/geo-rows-fix` (WIP `b43500a`), `fix/geo-g1g2-rollback` (`e75d517`).
- Salvate in Git le sonde che esistevano solo in `/tmp`.
- Escluso `tests/bBasket.Api.Tests/Extraction/ZzDebugProbe.cs` (debug con percorso `/tmp` fisso), ancora non tracciato nel worktree `agent-a66d343889bc1b313`.
- Aggiornati LATEST e TASKBOARD.

## Test ed evidenze
| Comando/ID test | Ambiente | Exit | Esito |
|---|---|---|---|
| `dotnet build -c Release -warnaserror` su `201b5f6` | bStation, SDK 10.0.404 | 0 | PASS |
| `dotnet test` con PostgreSQL 18.7 su `201b5f6` | usa-e-getta | 0 | 1342/1342 |
| stesso, con WIP `b43500a` unito | idem | 1 | 1374/1382, 8 falliti |
| stesso, su `e75d517` | idem | 0 | 1308/1308 |
| `ReceiptRefinerAdversarialTests` contro `201b5f6` | idem | 1 | non compila (usa un membro nuovo del rilevatore) |
| sonde `AdversarialProbe` su `201b5f6` | sintetico | 0 | esiti registrati riprodotti |
| frontend lint, typecheck, api:check, build; npm audit high | Node 26.13.0 | 0 | PASS |
| gitleaks (range non pushato e sorgenti) | docker | 0 | nessun segreto |
| `Invoke-ComposeSmoke.ps1` con tag `verify-*` | compose isolato, AI fake | 0 | PASS |

Non eseguiti: CI su GitHub per i commit GEO (parte solo su `dev`/`main`/PR), prove live, browser, replay sugli scontrini privati (i numeri «44/46» e «9/9» del recap non sono stati riverificati).

## Blocchi/rischi
- G1/G2 non rilasciabili; G4c senza ri-verifica.
- Il repository è pubblico.
- Dati della demo ed evidenze private solo su bStation, restore mai provato.

## Ripresa
Passo 1 di [LATEST](LATEST.md): decisione del committente su come aggiornare `origin/dev`. Non rifare le verifiche sopra se `201b5f6` ed `e75d517` sono invariati.
