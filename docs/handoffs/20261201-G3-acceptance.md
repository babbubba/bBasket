# Handoff G3-acceptance / G3 / subagent test

- Timestamp UTC: 2026-12-01
- Parent session ID / task packet path: coordinatore M3; packet nel prompt del coordinatore (test di accettazione G3)
- Handoff file destination and transfer to coordinator (source + canonical path): `docs/handoffs/20261201-G3-acceptance.md` committato su `feature/g3-acceptance` nel worktree `C:\source\repos\babbubba\bBasket-g3`
- Active lock paths / claimed UTC: nessuno
- Autore/role (coordinator/subagent): subagente test
- Requested / actual model ID and effort (Unknown if not exposed), profile, routing reason: sonnet / medium richiesti; actual Unknown; test di accettazione
- Escalation (prior attempts, cause, next model) / delegation count: nessuna / 0
- Usage metrics if exposed: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD: `feature/g3-acceptance`, start `1420430` (dev), end vedi `git log`
- Assigned task, R IDs, gate, owner: G3 acceptance A/B; gate G3 (non approvato da questo handoff)
- Stato proposto: REVIEW (fake provider, nessun live)
- Handoff precedenti consultati: T21 alias, T24 proposte/relink, T25 orchestrazione
- Spec/ADR e versione consultate: AGENTS.md (baseline 3.4), 08-quality-release.md (riga G3)

## Scope e risultato
Un test HTTP end-to-end autenticato A->B con specialisti AI fake (`G3AcceptanceTests`), piu' il caso contestuale curatore. Evidenza: `docs/evidence/20261201-G3-acceptance.md`. Tutti i passi 1-8 PASS; il 9 (admin modelli) e' referenziato a `AiConfigurationHttpTests`. Non-scope: live, UI, G4-G6.

## Modifiche
- Nuovo `tests/bBasket.Api.Tests/G3AcceptanceTests.cs` (2 test).
- `ReceiptResolutionTests.cs`: solo visibilita' test (`World`, `Run`, `Item`, `Fragment`, `Build` da private a internal, `ChainId` settabile) e nuovo overload `BuildOn(date, ...)` con data dello scontrino; nessun cambio di comportamento.
- BUG DI PRODOTTO corretto (minimo): `Api/Catalog/CatalogLinking.LineText` ora usa `ReceiptLineText.Resolution` come il routing T25. Prima l'alias creato da `from-line` conteneva gli importi stampati e non combaciava mai con lo scontrino di B (B irrisolto). Una riga di codice + using. Nessun file di `Api/Receipts` toccato.

## Test ed evidenze
| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| `run-tests.ps1 -Filter FullyQualifiedName~G3AcceptanceTests` | SDK 10.0.403, PostgreSQL 18.7 locale, fake | 0 | 2/2 | console |
| `run-tests.ps1 -SkipRestore` (suite completa) | idem | 0 | 242/242 | console |
Prima della correzione il passo 5 falliva (ProductId null per B). Non eseguiti: modelli live (coordinatore), frontend.

## Blocchi/rischi
- Il test contestuale usa solo un item Brand: `CatalogProposalTests.Curator_proposes...` assume `payload.name` in ogni proposta del workspace `CuratorMember` (dipendenza d'ordine preesistente, da rendere robusta).
- La conferma di A usa l'attestazione di copertura perche' il layout fixture ha copertura incompleta.
- Relink: `match=Linked` (link di `from-line` conservato), `AliasMatch` coperto da `CatalogRelinkTests`.
- Se `dev` cambia `LineText` o `ReceiptLineText.Resolution` in parallelo, ricontrollare la coerenza (alias creato con lo stesso testo usato dal resolver).

## Ripresa
Coordinatore: integrare il branch, valutare G3 con l'evidenza e lo smoke live separato. Da NON rifare: test A/B, fix `LineText`. Checklist: diff reviewed, tests recorded, secrets excluded, handoff persisted, coordinator notified tramite report finale. TASKBOARD e LATEST non modificati.
