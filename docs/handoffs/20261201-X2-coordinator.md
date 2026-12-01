# Handoff 20261201 / X2 / coordinatore (recupero, consolidamento, preview)

- Autore/role: coordinatore (sessione di recupero dopo interruzione per quota). Modello: claude-opus-5-5. Nessun subagente usato.
- Branch: `feature/x2-acquisition-fixes` (worktree `bBasket-x2`); start `e13beb4` locale (C2 già fuso, non pubblicato) + modifica non committata `ResolutionCalls` 6; end `5331147` + commit documentale.
- Stato proposto: X2 REVIEW (integrato, testato, smoke live integrato; difetti residui elencati). T33: difetto resolver chiuso (vedi sotto).
- Handoff consultati: [X2-A2](20261201-X2-A2-transcription.md), [X2-B2](20261201-X2-B2-semantics.md), [X2-C2](20261201-X2-C2-geometry-resolver.md). Evidenza: [X2 integrazione live](../evidence/20261201-X2-integration-live.md).

## Fatto
- Recupero: nessun merge/rebase interrotto; unica modifica locale non committata (`ResolutionCalls` 4→6) conservata e completata. Nessun reset/stash/clean.
- Integrazione: A2 già presente; C2 fuso (`e13beb4`); B2 fuso (`d6bf980`) senza conflitti (la riga `[0,0,1006,10]` di A2 conservata). OpenAPI esportato dal backend consolidato = documento committato (salvo `servers`); client generato coerente (`api:check` 0), `boxQuality` nel client e in UI.
- Correzioni: budget `ResolutionCalls` 6 / `MaxCallsPerJob` 30 (`f10eff6`); fusione conservativa delle letture al taglio dei tile, difetto R5 (`826b7f9`); valuta senza token = avviso (`5331147`).
- Verifiche: refiner chiamato sul JPEG del tile prima del riporto al segmento; scadenza job fissa 10 min, durata massima osservata 195 s; nutrizione non toccata (suite completa verde, `AiEvidence` invariato).
- T33: ProductResolver v3 a lotti da 10, 11 chiamate live su 7 documenti tutte valide, nessun `Failed:Truncated`/`InvalidSchema`; R4/R5 passano da `Partial` a `Complete`. Il difetto di T33 è chiuso; T33 resta REVIEW solo per eventuali altri criteri.

## Test
Vedi evidenza: suite completa 425/425 (exit 0, SDK 10.0.404 + PostgreSQL 18.7), lint/typecheck/api:check/build 0, smoke PWA live su 7 documenti + replay R2 con catena, viewport 100/170/200% e mobile. Non eseguiti: Android (fuori scope), CI su `dev` (vedi LATEST).

## Rischi / difetti residui
Elencati nell'evidenza (pagamenti del footer interpretati male o contati due volte, `UncitedRow` rumorosi sulla ricevuta POS, riga fantasma con importo null al taglio, P.IVA corta su R3, riquadri stimati densi). Nessuno causa perdita silenziosa di righe; il pagamento R2 errato non è segnalato (proposta nel punto 1 dell'evidenza).

## Ripresa
Prossimo passo: collaudo personale con la nuova preview dopo autorizzazione all'aggiornamento di `bbasket-personal`. Candidati di lavoro successivo: segnalazione della differenza dei pagamenti nelle bozze estratte; esclusione delle righe POS dalle `UncitedRow`. Worktree `bBasket-x2a/b/c` e relativi branch rimovibili: contenuto integrato in `feature/x2-acquisition-fixes` e pubblicato. Stack isolato `bbasket-x2-live-826b7f9` (porta 58464, account sintetici) spegnibile con `docker compose -p bbasket-x2-live-826b7f9 down`.
