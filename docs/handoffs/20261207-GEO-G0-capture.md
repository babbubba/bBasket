# Handoff geo-capture / GEO-G0 / worker-light

- Timestamp UTC: 2026-12-07
- Parent session ID / task packet path: coordinator task packet GEO-G0 (inline prompt)
- Handoff file destination and transfer to coordinator (source + canonical path): docs/handoffs/20261207-GEO-G0-capture.md
- Active lock paths / claimed UTC: none
- Autore/role (coordinator/subagent): subagent
- Requested / actual model ID and effort: worker-light / claude-sonnet-5-5, effort Unknown
- Escalation / delegation count: none / 0
- Usage metrics: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD: feature/geo-capture, start 948cf78 (docs GEO-UX-* not present in this worktree), docs-only commit
- Assigned task, R IDs, gate, owner: GEO-G0, geo-capture
- Stato proposto: DONE candidate (diagnosis; no code change)
- Handoff precedenti consultati: none
- Spec/ADR e versione consultate: AGENTS.md only

## Scope e risultato
Verdict: the 1080x1920 WebP originals are NOT produced by the app. External.

Evidence:
- Client: `receipt-capture.html:6-7` two plain `<input type=file accept="image/jpeg,image/png,image/webp">` (camera one with `capture="environment"`). `receipt-capture.ts` `pick()`/`upload()` hash `page.file.arrayBuffer()` and send `body: { file: page.file }` unchanged. No canvas/toBlob/createImageBitmap/compression code anywhere in `src/frontend/src` (grep).
- Server: `ReceiptUploadService.PreparePageAsync` (l.66) stages the received bytes as the original; only a separate derived JPEG q90, max side 2400, is created (`ReceiptImageDecoder.cs:61,71`). Limits 15 MB/image, 40 Mpx, 100 MB/upload (`ReceiptImageDecoder.cs:5-12`): a 12 Mpx camera JPEG fits, no pressure to compress.
- Sample metadata (private, read-only): RIFF/WebP VP8X + ICCP (456 B) + lossy VP8; canvas exactly 1080x1920; no EXIF, no XMP. A camera original is JPEG/HEIC, >=12 Mpx, with EXIF. Exactly 1080x1920 lossy WebP with ICC and no EXIF = an already downscaled/re-encoded file (screenshot, messaging/share pipeline, scanner/gallery export) picked from the file chooser. Exact tool not identifiable from metadata.
- Browser re-encode excluded: no such code exists, and canvas WebP output has no ICC chunk.

## Modifiche
No code change. Lint/typecheck/build NOT RUN (no change; no node_modules in worktree).
Optional proposal (not implemented): in `pick()` decode with `createImageBitmap(file)` and, if max(width,height) < 1200, show a non-blocking hint ("Immagine piccola WxH: per testi leggibili usa la foto originale della fotocamera"), never reject.

## Test ed evidenze
| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| grep canvas/toBlob/createImageBitmap in src/frontend/src | local | 0 | no hits | above |
| WebP chunk parse of sample | python3 -I | 0 | VP8X, ICCP, VP8 (no EXIF) | 1080x1920 |
Lint/typecheck/build: NOT RUN.

## Blocchi/rischi
Exact source tool unknown; ask the user how the photo was added (camera button vs gallery/share).

## Ripresa
Coordinator: relay recommendation: use the camera button ("capture"), or pick the original JPEG/HEIC from the gallery, not a screenshot/messaging/shared copy; for long receipts shoot overlapping segments (up to 10 pages) rather than one tall image. Optionally task the small-image hint. Checklist: diff reviewed, tests recorded, secrets excluded, handoff persisted, coordinator notified.
