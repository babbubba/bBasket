# Handoff review-ux / U1 + UXC-1…9 / subagent

- Timestamp UTC: 2026-12-07T06:52Z
- Parent session ID / task packet path: coordinator GEO-UX session / task packet in the coordinator prompt (U1 + UXC-1…9, contract B links-v1 update)
- Handoff file destination and transfer to coordinator (source + canonical path): `docs/handoffs/20261207-GEO-UXC-review.md` on `feature/geo-review-ux` (worktree `.claude/worktrees/agent-a9c456fc5ccc9cb2d`)
- Active lock paths / claimed UTC: `src/frontend/src/app/receipts/receipt-detail.*`, `receipt-evidence.*`, `receipts.css`, `receipt-lines.*`, `review-splitter.ts`, `review-preferences.ts`, `review-links.ts`, shell `app.*`, `home.*` (claimed 2026-12-07); released with this handoff
- Autore/role (coordinator/subagent): subagent review-ux
- Requested / actual model ID and effort (Unknown if not exposed), profile, routing reason: claude-opus-5-5, effort Unknown; visual/front-end development
- Escalation (prior attempts, cause, next model) / delegation count: none / 0
- Usage metrics if exposed: NOT AVAILABLE (one context compaction)
- Branch/worktree, start HEAD, end HEAD (or uncommitted diff): `feature/geo-review-ux`, start `bcaa78d` (dev), end = handoff commit after `e0bb906`
- Assigned task, R IDs, gate, owner: U1, UXC-1…9 (GEO-UX-PLAN §2, §7.7, §8, §12; GEO-UX-CONTRACTS §1, §3 contract B, §4 contract C, §6), owner review-ux
- Stato proposto (DONE candidate / REVIEW / BLOCKED / INCOMPLETE): DONE candidate for U1 and UXC-1…9 phase 1; the contract-C toggle (normalized/original) is not started and waits for the frozen DTO
- Handoff precedenti consultati: `20261207-GEO-C-items-ux.md`, `LATEST.md`
- Spec/ADR e versione consultate: GEO-UX-PLAN.md, GEO-UX-CONTRACTS.md (bcaa78d), `docs/design/receipt-review-compact-mockup.html`, AGENTS.md

## Scope e risultato
Goal: turn the receipt review into a compact operator workstation without losing any existing function. Out of scope: backend, generated client, receipt-capture, contract C (normalized image).

Completed (verified with the synthetic harness, see Tests):
- U1: marks are transparent when idle. Full highlight only for the selected row and the row under the pointer, with their links (contract B `lineLinks`, annotations). An estimated box becomes a dashed margin band labelled «posizione stimata». Fragments cited by no line are not drawn. The legend matches the real colours, and the green base style is removed.
- UXC-1:
  - 44 px page bar: back, status, merchant, version tabs (only when a published revision exists), «Lettura incompleta» flag with a note, Foto (not wide), Altro menu (lifecycle actions).
  - The notice can be closed.
- UXC-2/3:
  - Fixed-height desktop workspace (≥64rem × ≥37.5rem): image | splitter | editor, with independent scrolls and no page scroll.
  - Splitter: `role=separator`, 25–65 %, arrows ±2 (Shift ±10), Home/End, drag with pointer capture, double click resets to 42 %. The position is remembered.
- UXC-4: persistent bar with Quadratura (Stampato · Calcolato · Δ, with the long label kept for screen readers), state badge and status line. Salva and Conferma (with a blocker count) stay visible. The editor container query shortens the bar.
- UXC-5:
  - Items table in receipt order, 32 px rows (density toggle 40 px), inline editing.
  - Status icon (! ? + ✓, with text) and AI, promo, sconto and ↳N chips.
  - Expandable detail of 115–135 px: printed text, «Confermo l’importo», anomaly link, notes and relations with «Vai alla riga N», «Mostra nella foto» and «Rimuovi riga».
  - Filter «Da verificare N» and ▲ i/N ▼.
  - Resolution and comparison sections collapsed by default.
- UXC-6: shortcuts Alt+↓/↑, Alt+Shift+↓/↑ (next flagged row with its detail open), Alt+Enter, Alt+F, Ctrl/⌘+S and Esc. They are disabled when a foreign modal is open or the tab is not the draft. The help is in the «Tasti» popover.
- UXC-7, smartphone:
  - One-line sticky Quadratura with short tab labels.
  - Two-line 55 px list, editor in a bottom sheet with ‹ i/N › and sticky actions.
  - Sticky action bar (it becomes static while typing), confirm as a bottom sheet, no horizontal scroll.
- UXC-8: Conferma opens a popover on desktop and a bottom sheet on smartphone, with blockers, the coverage attestation and the deviation reason. Lifecycle actions open a modal dialog from the Altro menu.
- UXC-9: the shell sidebar auto-collapses on the receipt detail and the user's choice is restored on exit. Content is full width with reduced padding while reviewing.
- Preferences `bbasket.review.v1` (ratio, compact, flaggedOnly) in localStorage with try/catch; the page works with storage blocked.

Acceptance:

| Viewport | Before: rows at load | After: rows at load / with one detail open | Target | Result |
|---|---|---|---|---|
| 1366×768 | 0 | 16 / 12 | ≥15 / ≥10 | PASS |
| 1280×720 | 0 | 14 / 10 | ≥13 / ≥8 | PASS |
| 1440×900 | 1 | 20 / 15 | ≥19 | PASS |
| 1920×1080 | 4 | 26 / 22 | ≥24 | PASS |
| 375×812 | 0 (4 after scrolling) | 8 at load, 9 after the header scrolls | ≥8, no horizontal scroll | PASS |

- Values are identical in light and dark themes.
- Page scroll on desktop: 0 (before 6.5–6.9k px). Horizontal overflow: 0 at every viewport, and also at 1024×768, 800×1280, 1280×560 and with the sheet open.
- Quadratura, Salva and Conferma stay visible after scrolling the item panel to the end.
- «Before: with one detail open» is not applicable: the old layout had no collapsible detail. GEO-C measured 6/0 and 7/0.

## Modifiche
- `8e3d5ad` feat(review-ux): UXC-1..8 compact review workstation.
  - Files: `receipt-detail.{ts,html,css}`, `receipt-evidence.{ts,html}`, `receipts.css`, new `receipt-lines.{ts,html,css}`, `review-splitter.ts`, `review-preferences.ts`.
  - The obsolete `.editable-line` styles were removed.
- `e0bb906` feat(review-ux): UXC-9 sidebar auto-collapse while reviewing: `app.{ts,html,css}`, `home.{html,css}`. The back button is projected into the page bar through `[pageBack]`.
- `31714b8` feat(review-ux): U1, already committed before UXC: `receipt-evidence.*`, `review-links.ts`, `receipts.css`, `receipt-detail.*`.
- No API, schema or generated client changes. `review.lineLinks` is read tolerantly (null or absent; only `Discount` and `QuantityDetail`).

## Test ed evidenze
| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| `npm run lint` (eslint + routes:check) | Node 26.13.0, Angular 22.3 | 0 | PASS | scratchpad `review-ux/lint.log` |
| `npm run typecheck` | idem | 0 | PASS | `review-ux/typecheck.log` |
| `npm run build` | idem | 0 | PASS, 0 warnings | `review-ux/build.log` |
| `measure.mjs` before/after, 5 viewports × light/dark | headless Chromium + playwright-core, synthetic 40-item fixture | 0 | PASS (table above) | `review-ux/measure-after.jsonl`, `before-*.png`, `after-*.png` |
| `parity.mjs` | idem | 0 | 38/38 PASS | `parity-*.png` |
| `parity2.mjs` | idem | 0 | 8/8 PASS | `parity2-*.png` |

The parity checks cover:
- Sync in both directions, including the discount link and the promo annotation.
- Hover highlight.
- Filter and its persistence.
- All shortcuts.
- «Mostra nella foto».
- Ctrl+S PATCH.
- Attestation POST.
- Splitter: keys, clamp, drag and reload.
- Confirm popover with deviation: POST with mode, reason and coverage attestation.
- Altro menu with the modal dialog.
- Tasti popover.
- Sidebar collapse and restore.
- Storage blocked.
- Duplicate panel.
- Published and history views.
- Mobile: sheet, ‹ i/N ›, confirm sheet and Foto dialog.
- Secondary sections closed by default.
- Dati and Pagamenti tabs.
- Manual «Aggiungi riga».

All of this is fake/synthetic: there are no live API calls, no real data and no AI.

The harness polyfills `crypto.randomUUID`: the fake origin `http://bbasket.test` is not a secure context. This is not an app change; in production the app runs on HTTPS.

Not run:
- Firefox/Safari and a real device (Chromium only).
- The live demo, which is not authorized.
- A screen reader test (semantics verified in code only).

## Blocchi/rischi
- The contract-C toggle (normalized/original image with transformed quads) is not implemented. It needs the frozen DTO:
  - `images[].normalized`: href, geometryVersion, 3×3 `toDerivative`, width and height.
  - `segments[].geometry.coordinateSpace` and `geometryVersion`.
- The detail height depends on content: several anomalies or notes can exceed 140 px. It measured 115–135 px with the fixture.
- On a narrow editor (1024 px or splitter at 65 %) the two toolbar rows wrap to three or four. Everything is still reachable, but fewer rows are visible.
- The confirm and keys popovers are non-modal (Popover API with light dismiss); the action dialog stays modal.
- Ownership is released. TASKBOARD and LATEST were not touched. Not pushed or merged.

## Ripresa
1. When the contract-C DTO is frozen, add the normalized/original toggle in `receipt-evidence` (displayBox from `toDerivative`) behind a tolerant reader.
2. The coordinator reviews and integrates `feature/geo-review-ux` into dev.
3. Do NOT redo the measurements or parity unless the layout changes; the scripts are in the coordinator scratchpad `review-ux/`.

Checklist:
- diff reviewed ✔
- tests recorded ✔
- secrets/real data excluded ✔
- handoff persisted ✔
- coordinator notified via SubagentHandback ✔
