# 09 — Riutilizzo e dipendenze (Slice 01)

Goal: first working vertical, avoid infrastructure reinvention. Adopt chosen Quartz.NET + PostgreSQL (02/ADR-07), version pinned M0; use official schema, no custom lease queue, keep business recovery/idempotency. Official documentation: https://www.quartz-scheduler.net/documentation/quartz-4.x/tutorial/job-stores.html ; https://www.quartz-scheduler.net/documentation/best-practices.html ; https://www.quartz-scheduler.net/documentation/quartz-4.x/how-tos/retrying-failed-jobs.html . Quartz Apache 2.0 (verify package/transitive licenses before adoption). Hangfire and Wolverine not selected.

## Librerie prioritarie approvate dal committente

| Libreria | Utilizzo in bBasket | Priorità | Task |
|---|---|---|---|
| [Microsoft.Extensions.AI](https://learn.microsoft.com/en-us/dotnet/core/extensions/artificial-intelligence) | IChatClient, astrazione provider, middleware, DI e telemetria redatta; bridge Microsoft.Extensions.AI.OpenAI | Alta | T02/T12 |
| [OpenAI .NET SDK](https://github.com/openai/openai-dotnet) | Chat Completions OpenAI-compatible verso Sparky, input multimodale, custom endpoint | Alta | T02/T12 |
| [JsonSchema.Net](https://www.nuget.org/packages/JsonSchema.Net/) | Validazione JSON Schema di tutti gli output strutturati degli specialisti prima del mapping | Alta | T12 |
| [SkiaSharp](https://github.com/mono/SkiaSharp) | Decode/rotate/crop/resize, derivati senza metadata sensibili, asset nativi Linux | Alta | T09 |

Adottare queste quattro librerie come default del piano, non come semplici suggerimenti facoltativi. Le versioni stabili e reciprocamente compatibili vengono fissate al task pertinente, con controllo licenza, vulnerabilità, dipendenze native e transitive. Se una incompatibilità reale impedisce l'adozione, documentare evidenza e soluzione minima in ADR; niente sostituzioni silenziose o implementazioni custom equivalenti. Non bloccare l'intero M0 per una libreria che verrà integrata in T09/T12. Non duplicare stack di provider.

### Integrazione concreta
- T02/T12: OpenAI SDK (`OpenAI`) con custom base endpoint privato obbligatorio (fail closed se assente, nessun default cloud), `ChatClient` e bridge `Microsoft.Extensions.AI.OpenAI` / `AsIChatClient()` verso `IChatClient`. Riferimento: https://learn.microsoft.com/dotnet/api/microsoft.extensions.ai.openaiclientextensions.asichatclient . Un solo adapter IAiProvider di dominio; middleware per timeout/telemetria redatta, retry unica policy e conteggio effettivo, nessuna automatic function invocation. Verificare immagine, schema e finish reason sul build llama.cpp effettivo; se bridge perde capability necessaria, usare SDK diretto nel medesimo adapter per quella capability, senza secondo framework. HttpClient minimo solo se SDK incompatibile e motivato. Nessun contenuto/immagine/chiave nei log o span, niente cloud fallback.
- T12: JsonSchema.Net valida JSON effettivo contro schema versionato per specialista, draft JSON Schema fissato e riferimenti locali (no fetch di $ref remoto); distinguere errore JSON/schema da violazione semantica/ledger. Validazione locale sempre, anche se provider genera JSON vincolato. Usare System.Text.Json per serializzazione/mapping tipizzato, non scrivere un validator generico.
- T09: SkiaSharp e pacchetto Linux native assets compatibile con immagine Docker e architettura effettiva; prova decode/EXIF orientation, crop/resize non distruttivo e re-encode senza metadata non necessari, limiti pixel/byte prima di decodifica piena, disposizioni delle risorse e coordinate verso originale; originale immutabile. Nessun OCR implicito. Riferimento: https://www.nuget.org/packages/SkiaSharp.NativeAssets.Linux/ .

## Altre opzioni (non obbligatorie)

| Candidate | Scope | Decision |
|---|---|---|
| RapidOcrNet (https://github.com/BobLd/RapidOcrNet), PaddleOCR (https://github.com/PaddlePaddle/PaddleOCR) | optional OCR | NOT default, not mandatory spike, no CPU OCR requirement; evaluate only if vision failure observed and useful; Python separate optional process only if measurable advantage |
| PostgreSQL pg_trgm | candidate shortlist | reuse extension, no vector DB |
| Spesa (https://github.com/humanitiesNerd/spesa), Open Prices (https://github.com/openfoodfacts/open-prices), Receipt Wrangler, Grocy | references | optional study for ideas when needed; no code/data copied without compatibility/license check |
| [OpenCvSharp4](https://github.com/shimat/opencvsharp) + runtime `linux-x64.slim` | geometria della pagina (GEO-UX G4) | ADOTTATO con [ADR-37](../adr/DECISIONS.md#adr-37): solo `imgproc` su pixel decodificati da SkiaSharp, mai decodifica di byte caricati |
| Open Food Facts | external catalog | deferred integration, ODbL implications evaluate before import; no automatic ingestion |

Vision-first Qwen 3.5 vision candidate, model ID/availability and protocol M0. No second mandatory OCR pipeline, no parser per retailer. Official llama.cpp server docs https://github.com/ggml-org/llama.cpp/blob/master/tools/server/README.md ; installed build may differ. Reuse SDK if custom endpoint, multimodal and structured outputs work; verify with actual server. Domain ledger, catalog/alias scope, versioned formats, authorization/source lifecycle and deterministic orchestration remain custom. Simple decimal conversion in .NET, no unit framework needed. Codex checks maintenance, license, compatibility .NET/Docker/native runtime, security/transitive deps and actual value before adding dependency; pin and record decision. No new long comparative benchmark. No runtime proof claimed here.
