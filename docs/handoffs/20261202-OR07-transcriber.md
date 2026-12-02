# Handoff OR07 / transcriber / subagent

- Branch/worktree: feature/or-transcriber, C:\source\repos\babbubba\bBasket-or-c
- Task: OR07 (OPENROUTER-INTEGRATION-PLAN 3.3, ADR-33). Stato proposto: DONE candidate (live probe NOT RUN by design).
- Spec consultate: plan 3.3, AGENTS.md.

## Scope e risultato
Contratto generalista `receipt-layout-json-v1` per ReceiptTranscriber; il formato nativo `receipt-layout-v1` (Sparky) e' invariato.

## Modifiche
- `Ai/Schemas/receipt-layout-json-v1.json` (embedded, max 400 righe, 24 celle, text 512, cella 256, bbox int 0..1005 come tolleranza nativa).
- `Extraction/ReceiptLayoutJsonReader.cs`: valida con lo schema, mappa a `AiReceiptLayout`. Box = stessa conversione nativa (`ReceiptLayoutReader.BoxOf`, nuovo helper internal su `Share`); Quality sempre Estimated (coordinate cloud mai precise, il refiner resta applicabile); bbox invalido = null; righe vuote scartate; testo con celle = celle non vuote unite da spazio, altrimenti vince il testo stampato e le celle restano.
- `AiContracts`: `ReceiptLayoutJson` (schema + parser, ctor ibrido `announceSchema`), `VersionFor(specialist, provider)`.
- `HarnessReceiptExtractor` (in ReceiptExtractorStage.cs): param opzionale `AiConfigurationStore? configuration`; sceglie il contratto da `pin.Provider` via `ReceiptTranscriberContract.For`. Un solo formato per job, nessun retry.
- Test `ReceiptLayoutJsonTests.cs`; `tests/smoke/or-transcriber-probe.md` (non eseguito).

## Integrazione (coordinatore)
1. `AiConfigurationStore.ResolvePinAsync`: `pin with { Version = AiContracts.VersionFor(specialist, pin.Provider) }` (oggi forza il v1: con pin OpenRouter l'harness darebbe InvalidInput).
2. Il DI risolve l'AiConfigurationStore scoped (gia' registrato) nel nuovo parametro; nessun altro cambio.
3. Il provider OpenRouter deve usare `request.Schema` (presente per questo contratto) come response_format.

## Test ed evidenze
| Comando | Exit | Esito |
|---|---|---|
| dotnet test tests/bBasket.Api.Tests (full, DB 55435) | 0 | 489/489 passati |
Test mirati: ReceiptLayoutJsonTests, ReceiptLayoutReaderTests, AiHarnessTests verdi. E2E a livello harness+FakeAiProvider con pin OpenRouter (stage completo con DB non coperto: la scelta e' coperta da `ReceiptTranscriberContract.For`). Probe live: NOT RUN.

## Rischi / Ripresa
- Output cloud 4096 token possono troncare tile molto fitti (stessa soglia nativa). OR08: probe live autorizzato.
