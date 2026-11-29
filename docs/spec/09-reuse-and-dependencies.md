# 09 — Riutilizzo e dipendenze (Slice 01)

Goal: first working vertical, avoid infrastructure reinvention. Adopt chosen Quartz.NET + PostgreSQL (02/ADR-07), version pinned M0; use official schema, no custom lease queue, keep business recovery/idempotency. Official documentation: https://www.quartz-scheduler.net/documentation/quartz-4.x/tutorial/job-stores.html ; https://www.quartz-scheduler.net/documentation/best-practices.html ; https://www.quartz-scheduler.net/documentation/quartz-4.x/how-tos/retrying-failed-jobs.html . Quartz Apache 2.0 (verify package/transitive licenses before adoption). Hangfire and Wolverine not selected.

| Candidate | Scope | Decision |
|---|---|---|
| OpenAI .NET SDK (https://github.com/openai/openai-dotnet) | provider client / custom endpoint | first candidate T02/T12; raw HttpClient minimal adapter only if incompatibility; no duplicate stacks |
| Microsoft.Extensions.AI (https://learn.microsoft.com/en-us/dotnet/core/extensions/artificial-intelligence) | IChatClient abstraction, middleware | optional if reduces code, no MAF required |
| JsonSchema.Net (https://www.nuget.org/packages/JsonSchema.Net/) | JSON Schema validation | candidate T12, validate output independently of constrained generation |
| SkiaSharp (https://github.com/mono/SkiaSharp) | rotate/crop/resize/EXIF-safe derived images | candidate T09, verify Linux native assets and decoder security |
| RapidOcrNet (https://github.com/BobLd/RapidOcrNet), PaddleOCR (https://github.com/PaddlePaddle/PaddleOCR) | optional OCR | NOT default, not mandatory spike, no CPU OCR requirement; evaluate only if vision failure observed and useful; Python separate optional process only if measurable advantage |
| PostgreSQL pg_trgm | candidate shortlist | reuse extension, no vector DB |
| Spesa (https://github.com/humanitiesNerd/spesa), Open Prices (https://github.com/openfoodfacts/open-prices), Receipt Wrangler, Grocy | references | optional study for ideas when needed; no code/data copied without compatibility/license check |
| Open Food Facts | external catalog | deferred integration, ODbL implications evaluate before import; no automatic ingestion |

Vision-first Qwen 3.5 vision candidate, model ID/availability and protocol M0. No second mandatory OCR pipeline, no parser per retailer. Official llama.cpp server docs https://github.com/ggml-org/llama.cpp/blob/master/tools/server/README.md ; installed build may differ. Reuse SDK if custom endpoint, multimodal and structured outputs work; verify with actual server. Domain ledger, catalog/alias scope, versioned formats, authorization/source lifecycle and deterministic orchestration remain custom. Simple decimal conversion in .NET, no unit framework needed. Codex checks maintenance, license, compatibility .NET/Docker/native runtime, security/transitive deps and actual value before adding dependency; pin and record decision. No new long comparative benchmark. No runtime proof claimed here.
