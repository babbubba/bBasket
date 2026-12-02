# Handoff coordinatore — epic OR (OpenRouter), sessione 2026-12-02

**Branch:** `feature/or-epic` (da `dev` 37c34fb) → integrato in `dev`. **Stato:** OR01–OR03, OR05, OR07 DONE (fake/replay); OR04 e OR06 REVIEW; OR08 BLOCKED (live). Gate OR-G1…G4 **non** PASS.

## Fatto
- OR01 (`003048e`): ADR-33 (cloud opt-in per specialista, nessun fallback, adapter HTTP tipizzato per `usage.cost`), contratti `AiProviderKind.OpenRouter`, `AiUsageMetadata`, `AiProviderResult.Usage`.
- OR02/OR04 (`df311c5`, [handoff](20261202-OR02-OR04-provider.md)): `OpenRouterProvider`, `OpenRouterCatalog` (cache 15 min, stale su errore), router per `pin.Provider`, store multiprovider, API `providers`/`models`/`specialists`, compose opzionale. Probe = stub 501.
- OR03/OR06 backend (`9195e17`, [handoff](20261202-OR03-OR06-ledger.md)): `processing.ai_usage_calls` + budget, riga Pending prima del dispatch, costo Reported/Unknown/NotApplicable, Quartz Pending→Unknown, API `/admin/ai/usage/*`.
- OR07 (`27ed61d`, [handoff](20261202-OR07-transcriber.md)): contratto `receipt-layout-json-v1` per trascrittore OpenRouter, box sempre Estimated; LFM/Sparky invariato.
- OR05/OR06 UI (`006cd64`, [handoff](20261202-OR05-OR06-ui.md)): pannello provider/modello con ricerca, filtri, prezzi; dashboard `/admin/ai/consumi`.
- Integrazione coordinatore (`4a4bc38`): versione del pin per provider in `ResolvePinAsync` e nel pin OpenRouter; placeholder `openrouter-api-key` creato anche da update/start (upgrade senza reinstallazione); test adeguato.

## Evidenze
| Comando | Esito |
|---|---|
| `dotnet test tests/bBasket.Api.Tests` su `feature/or-epic` integrato (SDK 10.0.403 da `%TEMP%`, PostgreSQL 18.7 effimero porta 55433) | exit 0, 536/536 |
| `npm run api:check`, `typecheck`, `lint`, `build` (subagente UI, `006cd64`) | exit 0 |
| Chiamate OpenRouter reali, smoke Sparky live, verifica nel browser | **non eseguiti** |

## Aperto / rischi
1. **OR08 BLOCKED:** servono la chiave dedicata con tetto e l'autorizzazione esplicita alla spesa. Poi: smoke sintetico su 5 specialisti, mix Sparky+OpenRouter, confronto tra `usage.cost` e il costo per generation ID, lookup riconciliazione (`IAiGenerationCostLookup` oggi no-op), probe reale (oggi 501), `tests/smoke/or-transcriber-probe.md`.
2. Il trascrittore cloud non è verificato su modelli reali: OR-G2 resta aperto.
3. Gli endpoint `/admin/ai/usage/*` sono esportati in OpenAPI senza tipi di risposta e query, e la UI usa tipi locali: fare follow-up di tipizzazione backend.
4. UI non verificata nel browser (servono account pre-provisionati); l'evidenziazione della nav sulla route consumi non è verificata.
5. L'opt-in cloud per workspace multiutente è differito (ADR-33): nell'installazione personale vale l'abilitazione del deploy più l'assegnazione dell'admin.
6. Modelli senza `response_format` ricevono comunque `json_object` e possono essere rifiutati da OpenRouter (`require_parameters`): sono visibili come errore, nessun fallback.
7. Ambiente personale **non** aggiornato. I container di test `bbasket-or-testpg{,2,3}` erano già stati rimossi a fine sessione (verificato con `docker ps -a` il 2026-12-02: assenti); l'indicazione precedente «da rimuovere» era imprecisa.

## Consumi sessione
Subagenti (Sonnet, effort medium): provider ~224k token, ledger ~225k, trascrittore ~148k, UI ~171k (dal runtime). Il consumo del coordinatore (Opus) non è esposto dal runtime.

## Prossimo task eseguibile
Con autorizzazione e chiave: OR08 live. Senza: tipizzare OpenAPI usage (punto 3) e verificare l'UI nel browser su uno stack isolato con account sintetici.
