# Handoff UI10-smoke-brand / UI10 / smoke browser

- Timestamp UTC: 2026-12-01 19:05 UTC
- Parent session / task packet: UI10 subtask from `/root`; packet ID not provided.
- Handoff destination: `docs/design/handoffs/UI10-smoke-brand.md` in `C:/source/repos/babbubba/bBasket-ui-b`.
- Ownership: `tests/smoke/receipt-browser.mjs` and this handoff only; released at delivery.
- Role/model/effort: subagent; model and effort Unknown. No escalation or delegation. Usage metrics NOT AVAILABLE.
- Branch/worktree: `feature/ui-redesign-wb`, `C:/source/repos/babbubba/bBasket-ui-b`; start HEAD `ec0ba32eac1e2cab8082e6d08790ec4f60e6288d`; application commit `fca1030d6e0f4f98205286fd261c74040ef4ddfd`.
- Assigned scope: mechanical UI10 smoke adaptation; preserve all business assertions and existing 404/403/401 checks.
- Status proposed: REVIEW; static checks pass, browser smoke was not run.
- Startup: `docs/INDEX.md`, `docs/execution/TASKBOARD.md`, `docs/handoffs/LATEST.md`, template, redesign §4–5, UI stack README/client and UI05 handoff consulted. Initial worktree clean.

## Scope e risultato

- Tema: the authenticated mobile smoke opens the `Account` dialog, selects `Tema`, and closes the dialog before `Acquisisci foto`.
- Navigation: mobile and desktop smoke paths check the active `Scontrini` link on detail and after returning to the list. Existing cross-workspace 404, permission 403, expired-session 401 and functional assertions remain in place.
- Logout: manual desktop flow opens `Account` and selects `Esci`.
- Chrome TLS: optional `BBASKET_SMOKE_CHROME_SPKI` accepts one canonical base64 SHA-256 SPKI pin and passes only Chrome's leaf-SPKI exception flag. No `ignoreHTTPSErrors` or global certificate bypass. Optional `BBASKET_SMOKE_CHROME_PATH` selects Playwright `executablePath`; otherwise existing channel selection remains.

## Modifiche

- `tests/smoke/receipt-browser.mjs`: updated shell locators, mobile/desktop nav assertions, account menu flows, constrained SPKI option and executable path option.
- Business assertions and API expectations were not changed.
- Commit SHA: `fca1030d6e0f4f98205286fd261c74040ef4ddfd` (`test(ui): adapt browser smoke to redesign shell`; includes this handoff).

## Test ed evidenze

| Comando/ID test | Ambiente | Exit code | Esito |
|---|---|---:|---|
| `node --check tests/smoke/receipt-browser.mjs` | Node v26.13.0 | 0 | PASS |
| `git diff --check` | worktree UI | 0 | PASS |
| Playwright/browser, build, Docker | — | — | NOT RUN per incarico |

## Blocchi/rischi

- I nuovi flussi di shell non hanno evidenza runtime finché il browser smoke non viene eseguito sullo stack sintetico UI con il pin foglia corretto.
- Nessun file segreto, fixture reale o certificato aggiunto; nessun backend/schema/contratto modificato. Ownership rilasciata.

## Ripresa

Nel worktree UI, impostare `BBASKET_SMOKE_CHROME_SPKI` al digest SHA-256 Base64 dello SPKI del solo certificato foglia dello stack UI (dalla sua directory privata); impostare `BBASKET_SMOKE_CHROME_PATH` se serve un eseguibile locale. Eseguire il comando browser canonico con account sintetici e registrare exit code. Non impostare `ignoreHTTPSErrors`. Il coordinatore aggiorna board/LATEST.
