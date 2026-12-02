# Handoff OR-integration-tests / OR / subagent

- Timestamp UTC: 2026-12-02
- Parent session ID / task packet path: prompt del coordinatore
- Autore/role: subagent
- Branch/worktree, start HEAD, end HEAD: dev, C:\source\repos\babbubba\bBasket-dev, start 4b43f72, end vedi commit
- Assigned task: rigenerare snapshot OpenAPI/client dopo integrazione OR e verificare suite complete
- Stato proposto: DONE candidate
- Handoff precedenti consultati: 20261202-OR06b-openapi.md

## Scope e risultato
- Snapshot `src/frontend/openapi/api-v1.json` riesportato da host Development via ApiFactory (test temporaneo rimosso); `servers.url` invariato. Nuove rotte `/admin/ai/usage/reconcile`, `/admin/ai/usage/openrouter-key`, probe modificato, campi `reconciledCostUsd`/`costDiscrepancyUsd` in CallDto.
- Client rigenerato (index/sdk.gen/types.gen). Nessun tipo locale da sostituire: il frontend non referenzia probe/reconcile/key ne' i nuovi campi. Nessuna modifica UI.
- `receipt-result.json` non tracciato in root: preesistente, non incluso.

## Test ed evidenze
| Comando | Ambiente | Exit | Esito | Evidenza |
|---|---|---|---|---|
| dotnet test (filtro test export temporaneo) | SDK 10.0.403, fuori repo | 0 | PASS | 1/1 |
| npm run api:generate | node | 0 | PASS | 4 file |
| npm run api:check / typecheck / lint / build | | 0 / 0 / 0 / 0 | PASS | |
| node --test tests/smoke/live-openrouter | | 0 | PASS | 10/10 |
| dotnet test tests/bBasket.Api.Tests (completa, Postgres 18.7 effimero porta 55450, -p:NoWarn=NU1507 -p:TreatWarningsAsErrors=false) | SDK 10.0.403 | 0 | PASS | 547 superati, 0 falliti, 0 ignorati |
| dotnet ef migrations has-pending-model-changes (global.json temporaneamente 10.0.403, poi ripristinato con git checkout) | dotnet-ef 10.0.15 | 0 | PASS | nessun cambiamento al modello |
Container Postgres rimosso e verificato. Non eseguiti: test UI manuali, live smoke reale OpenRouter.

## Blocchi/rischi
Nessuno. TASKBOARD/LATEST non toccati.
