# Handoff GEO-B / receipt image geometric preprocessing — technology analysis and spike / subagent

- Timestamp UTC: 2026-12-07T05:50Z
- Parent session ID / task packet path: coordinator session 7dffc30a (inline task packet, analysis only)
- Handoff file destination and transfer to coordinator (source + canonical path): `docs/handoffs/20261207-GEO-B-preprocessing-tech.md` (written directly in the main checkout, uncommitted)
- Active lock paths / claimed UTC: none
- Autore/role (coordinator/subagent): subagent (analysis/spike)
- Requested / actual model ID and effort (Unknown if not exposed), profile, routing reason: requested not stated / actual claude-opus-5-5, effort Unknown; analysis + spike
- Escalation (prior attempts, cause, next model) / delegation count: none / 0
- Usage metrics if exposed: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD (or uncommitted diff): `dev`, start 518bfa8, end 518bfa8; only this handoff file added (uncommitted). No repo code, project, package, Dockerfile, config or data changed.
- Assigned task, R IDs, gate, owner: GEO-B — evaluate deterministic local preprocessing (orientation, edges, crop, deskew, perspective, optional dewarp, row detection) for photographed receipts; owner coordinator
- Stato proposto: REVIEW (analysis complete, recommendation needs coordinator/committente decision + ADR before implementation)
- Handoff precedenti consultati: none (TASKBOARD grep for geometry only)
- Spec/ADR e versione consultate: AGENTS.md, docs/spec/09-reuse-and-dependencies.md; code read: `Storage/ReceiptImageDecoder.cs`, `Extraction/ReceiptExtractionTiles.cs`, `Extraction/ReceiptBoxRefiner.cs` (headers), root `Dockerfile`

## Scope e risultato
Goal: choose the library and architecture for a deterministic geometric normalization stage (phase A: orientation/edges/conservative crop/deskew/perspective; B: physical row detection + association with LFM lines; C: dewarp only if needed). Non-scope: production code, AI calls, package adoption.

Done: library survey (OpenCvSharp4/5, SkiaSharp-only, Emgu CV, ImageSharp, Magick.NET), throwaway spike (OpenCvSharp4 slim + SkiaSharp, .NET 10) on the two private originals of the 2026-12-07 geometry evidence set, load test of the OpenCV native library inside the current API runtime image (`bbasket-api:local`, Ubuntu 24.04, glibc 2.39, `--network none`).

### Library comparison
| Option | License | .NET 10 / Linux x64 | Native deps / size | arm64 | Verdict |
|---|---|---|---|---|---|
| OpenCvSharp4 4.13.0.20261107 (also 4.14.0.20261127) + `OpenCvSharp4.official.runtime.linux-x64.slim` | Apache-2.0 (wrapper and OpenCV ≥4.5) | net8.0+ lib, loads on aspnet 10.0.15 Ubuntu 24.04 (verified) | only libc/libstdc++/libm/libgcc (glibc ≥2.27); no GTK, no FFmpeg, no Tesseract in slim; `libOpenCvSharpExtern.so` 61 MB (~25 MB gzip) + 1 MB managed | v4 slim arm64 not published (only `OpenCvSharp4.runtime.linux-arm64`); v5 has `official.runtime.linux-arm64.slim` | **Recommended** (API image is x64) |
| OpenCvSharp5 5.1.0.20261125 | Apache-2.0 | .NET 8+ | same layout, slim for x64 and arm64 | yes | README calls it the recommended line, but first release 2026-10/11: revisit after it matures |
| Full / headless OpenCvSharp runtime | Apache-2.0 + FFmpeg LGPL, Tesseract | yes | full needs GTK3; larger; FFmpeg/Tesseract not needed | — | Rejected (surface and size) |
| SkiaSharp only (already 4.158.0) | MIT | yes | already in image | yes | Feasible: EXIF (already done in `ReceiptImageDecoder`), perspective warp via 3x3 `SKMatrix` (spike: mean diff 1.5/255 vs OpenCV warp), rotation, pixel access. Missing: Otsu, adaptive threshold, morphology, connected components, robust line fit, 4-point homography solve, remap, Canny/contours/Hough: ~300–450 LOC of hand-written CV to test and maintain. Fallback if the native dependency is refused |
| Emgu CV | GPL-3.0 or commercial | yes | large | yes | Rejected (license) |
| ImageSharp (Six Labors Split License) | split/commercial | yes | managed | yes | Rejected: license conditions and no CV primitives (no contours, homography, CC) |
| Magick.NET (has deskew) | Apache-2.0 | yes | ~30+ MB native, wide decoder surface | yes | Rejected: deskew only, no geometry model |

Maintenance: shimat/opencvsharp active (pushed 2026-12-07, releases every 1–3 weeks, Apache-2.0). Security: the slim native library statically bundles codecs (libjpeg, libpng, libwebp, OpenJPEG, zlib): never decode untrusted bytes with OpenCV `imgcodecs`; keep decoding in SkiaSharp (already limited by `ReceiptImageLimits`) and hand raw pixels to `Mat`. Default OpenCV thread pool was 32 threads in the container: set `Cv2.SetNumThreads` explicitly.

### Spike results (two private originals, both 1080x1920 WebP ≈60 KB; sample L = long folded receipt on a wooden table, sample T = tilted receipt filling ~60% of width)
Acceptance-style measurements (numbers from `out/run-final.txt` in the scratchpad):

| Measure | Sample L | Sample T |
|---|---|---|
| Classic doc-scanner (Canny + largest 4-point contour) | NOT FOUND | NOT FOUND |
| Paper mask (V−S Otsu + morphology + largest CC): coverage | 38.7% | 58.0% |
| Paper touches frame top/bottom | yes/yes | yes/yes |
| Side edges (Huber line fit on row extents): slope L/R, inlier RMS, inliers <6 px | 2.00°/−0.04°, 2.3/2.4 px, 100%/98% | 1.12°/−1.40°, 1.0/0.7 px, 100%/100% |
| Width ratio top/bottom (perspective) | 1.178 | 1.145 |
| Text angle per 1/8 strip, original→normalized by edges only | 2.6 … −4.6 (spread 7.2°) | 1.6 … −4.2 (spread 5.8°) |
| A3: 4-line quad (side edges + text-row direction at 3/16 and 13/16 height), residual angle in central strips 2–7 | ≤0.8° (extremes −3.8/+6.0) | ≤0.8° (extremes −2.8/+4.6) |
| C-lite piecewise mesh (12 local homographies), residual central strips | ≤0.2° | ≤0.8° |
| Homography round-trip error orig→norm→orig | 0 px (float) | 0 px |
| Physical rows (projection, threshold only) | 58–60, many fused bands | 37 |
| Physical rows (projection + valley split of fused bands) | 80–82 | 38–42 |
| Reference: AI rows (layout-merged lines clustered by y) / visual count | 76 / ≈80 incl. QR artefacts | 39 / ≈38 printed rows + 1 rule |
| AI rows matched to a physical row (centre line), threshold only | 55/76 | 34/39 |
| AI rows matched, valley split, no warp at all | 72/76, median dy 4.4 px | 38/39, median dy 1.0 px |
| AI rows matched, valley split, A3 homography | 72/76, 4.1 px | 37/39, 1.1 px |
| AI rows matched, valley split, C-lite mesh | 73/76, 4.1 px | 36/39, 1.4 px |
| Time (unoptimised C#, per-pixel `At<>` loops) | mask+edges 110–180 ms, warp 3 ms, 2×121-angle skew search ~90 ms, mesh ~300 ms, rows 10–30 ms | similar |
| Peak working set (whole process, all variants, both images) | 225 MB | |
| Native package size | +61 MB uncompressed in image (+~25 MB compressed layer) | |

Key findings:
1. Long receipts extend beyond the frame: the standard "find 4-corner contour" approach fails on both samples. The robust model is two side edges (paper mask, line fit) plus horizontal direction from the printed rows (projection-profile angle), i.e. a 4-line quad.
2. The dominant distortion is not a global skew (−1.0°/+0.9°) but a rotation of the row direction along the receipt (7.2° and 5.8° from top to bottom): perspective plus curl/fold. Edge-only homography does not fix it; the 4-line homography fixes the central ~75% (≤0.8°); the extremes need local handling.
3. Row detection quality is driven by splitting fused bands, not by warping: with valley split, row matching against AI rows is the same with or without image normalization (72/76 and 38/39). Warping matters for association across the row width: at 4.6° over a 450 px wide receipt, the row at the right edge is ~36 px (≈2 rows at 17 px pitch) away from the row at the left edge, which is exactly the description/price mis-association risk. Rows must be modelled as tilted bands (quads), or computed in a locally deskewed frame.
4. The piecewise mesh tears glyphs at band seams (zoomed crop: a printed date row lost the top of its characters across a seam). Any image dewarp sent to the LFM or shown to users must be C1-smooth and integrity-checked; piecewise homographies are acceptable only for coordinate mapping, never for rendering.
5. Resolution limits: sample L has 12 px character height and 17 px row pitch (~10 px per character width); sample T 22 px. Interpolation from any warp costs ~1 px of sharpness, so geometric rendering will not make small print more legible; the benefit for transcription is mainly the conservative crop (60% of the frame was wood in sample L, so the model's input resizing gives more pixels to the text). The 1080x1920 ≈60 KB WebP originals look recompressed before upload (no client resize found in `receipt-capture.ts`); getting full-resolution camera originals is probably the largest single quality gain.
6. EXIF orientation is already handled by `ReceiptImageDecoder` (oriented derived JPEG). `ReceiptBoxRefiner` already contains a hand-written ink-band projection: phase B must replace or feed it with one shared row model, not add a second one.
7. QR codes and logos produce spurious rows and polluted angle estimates; they need explicit filtering (dense square blocks, glyph-size gate).

## Raccomandazione

Library: OpenCvSharp4 4.13.0.20261107 (or 4.14.0.20261127 after its two-week maturity) + `OpenCvSharp4.official.runtime.linux-x64.slim`, used only through core/imgproc on pixels decoded by SkiaSharp, behind one internal `IReceiptGeometryAnalyzer`; record in an ADR (new native dependency, license, size, no imgcodecs on untrusted input, thread limit, arm64 note: switch to OpenCvSharp5 slim if an arm64 API image is ever needed). SkiaSharp-only remains the documented fallback.

Architecture:
- Position: after `ReceiptImageDecoder` (original → oriented derived JPEG, unchanged) and before tiling. A new deterministic job step computes `PageGeometry` for each page and, when accepted, stores a normalized derivative (new content hash, originals and current derived untouched, no TTL change). Tiling, transcription, box refinement and row association run on the normalized derivative when geometry is Applied, otherwise on the derived image as today.
- Data model (per page, versioned, `GeometryVersion` + algorithm version): status Applied/Skipped(reason)/Rejected(reason); input space = derived image size; 3x3 homography derived→normalized and its inverse (double[9]); output size; crop rectangle inside the normalized space; quality metrics (mask coverage, edge inlier ratio/RMS, width ratio, per-strip angles before/after, row count); phase B: list of physical rows as quads (top/bottom y at left and right edge) in normalized space.
- Coordinate chain as composed 3x3 matrices: original —EXIF O→ oriented —scale S→ derived —H→ normalized —tile T_k→ tile. Store each, compose on demand; property test round-trip error < 0.5 px.
- Evidence representation: keep evidence boxes as axis-aligned rects in normalized-page space plus a reference to the page geometry. A rect plus H is lossless, so no polygon schema is required; quads are derived only when projecting onto the original/derived view. UI shows the normalized derivative by default when Applied (boxes stay rects) with an original toggle that draws projected quads. Rows in phase B are quads because tilt across the width is the actual association problem.
- Quality gates (any failure → Skipped, use derived image as today): paper coverage 15–95%; both edges ≥80% inliers within 0.6% of width and RMS ≤ 0.3% of width; side edges within 6° of each other; width ratio 0.75–1.33; text angle measured in ≥2 strips with a clear profile peak; after normalization the per-strip angle spread must not increase and central strips ≤1°; crop only outside the paper edges with a margin ≥2% of the paper width, only horizontally when the paper touches top/bottom of the frame; never crop on an uncertain edge; output never upscaled.
- Never render piecewise or non-smooth warps; never apply contrast stretching that clips (if any illumination normalization is added later it must be monotonic, keep faded strokes, and be applied only to the copy sent to the model, never to stored evidence views without toggle).

## Stima (AI-assisted hours)
| Phase | Content | Hours |
|---|---|---|
| ADR + dependency | ADR, central package versions, lock files, Docker build + native load smoke, notices | 2–3 |
| A | analyzer (mask, edges, 4-line quad, homography, conservative crop, gates), normalized derivative storage + `PageGeometry` persistence (migration), coordinate chain in tiling/merge/box refiner, UI normalized/original toggle, synthetic programmatic fixtures (no real photos), live smoke on private originals | 14–20 |
| B | shared physical row model (valley split, local angle, QR/logo filter), row quads, LFM line ↔ row association incl. price cells, integration with/replacement of `ReceiptBoxRefiner` bands, diagnostics | 10–16 |
| C | smooth (C1) dewarp from per-strip angles (spline displacement field + remap), glyph integrity check, gates | 12–20, defer: spike shows A3 + B already align central rows and row matching does not improve with mesh dewarp |

## Acceptance criteria (proposed)
- A: original bytes and current derived image unchanged (hash test); normalized derivative only when every gate passes, otherwise Skipped with reason in diagnostics; round-trip original↔derived↔normalized↔tile < 0.5 px; no crop inside paper edges on the private samples and on synthetic cases (paper touching frame, white background, missing edge, rotated 90°); per-strip residual text angle ≤1° in central strips on both private samples; no regression in live smoke transcription of the two samples (line count and totals); geometry step ≤300 ms per page and bounded threads.
- B: physical row count within ±2 of visual count on both samples after QR/logo filtering; ≥95% of AI rows associated to one physical row; price cells associated through the row quad at their own x; no change to Detected boxes; diagnostics record unmatched rows.
- C (only if A+B insufficient): no glyph tearing (seam check), residual ≤0.5° over ≥90% of height, fallback when not better.

## Modifiche
None in the repository except this handoff. Spike (throwaway, private, outside repo): `/tmp/claude-1000/-home-babbubba-repos-personal-bBasket/7dffc30a-e4e9-467b-be77-896ab277a19f/scratchpad/geo-b/spike/` (console project), outputs and overlays in `.../geo-b/out/` (private images derived from real receipts, not to be copied into the repo).

## Test ed evidenze
| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| `dotnet build -c Release` (spike) | .NET SDK 10.0.404, OpenCvSharp4 4.13.0.20261107 slim, SkiaSharp 4.158.0 | 0 | PASS | scratchpad build |
| `dotnet Spike.dll <out> L=… T=…` | host Linux x64 | 0 | PASS | `scratchpad/geo-b/out/run-final.txt`, overlays |
| `docker run --network none -v publish:/spike:ro --entrypoint dotnet bbasket-api:local /spike/Spike.dll probe` | Ubuntu 24.04.5, glibc 2.39, ASP.NET 10.0.15 | 0 | PASS: OpenCV 4.13.0 loads, adaptive threshold + webp round-trip OK | console |
| Repo test suites | — | — | NOT RUN | no repo code changed |
No AI calls. Live vs fake: real private originals, local only. AI row references come from stored layout diagnostics, not new inference.

## Blocchi/rischi
- Low-resolution, recompressed originals limit everything (12 px glyphs on long receipts); investigate the capture/upload path before investing in phase C.
- Text-angle estimation polluted by logos/QR; folds create angle discontinuities; white tables or receipts touching all borders defeat the paper mask (must fall back).
- +61 MB native library, statically linked codecs (CVE surface if imgcodecs used), default 32 threads, unmanaged memory requires strict disposal.
- OpenCvSharp4 is in maintenance mode in favour of OpenCvSharp5 (new); arm64 slim only in v5.
- Spike timing is unoptimised; optimized estimate 100–300 ms per page, to verify in implementation.
- Ownership released; no files locked.

## Ripresa
Next atomic step: coordinator decides library (OpenCvSharp4 slim vs SkiaSharp-only) and writes the ADR, then opens phase A task (feature branch from dev) with the data model and gates above. Do not redo the library survey or the spike; rerun the spike with `dotnet scratchpad/geo-b/spike/bin/Release/net10.0/Spike.dll <outDir> name=<image>|<layout-merged.json>` if new samples arrive. Checklist: diff reviewed (handoff only), tests recorded, secrets/private text excluded, handoff persisted, coordinator notified via report.
