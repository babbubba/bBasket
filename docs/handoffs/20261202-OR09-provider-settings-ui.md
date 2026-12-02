# Handoff 20261202 / OR09-provider-settings-ui / subagent

- Timestamp UTC: 2026-12-02T12:10Z
- Parent session ID / task packet path: coordinator prompt "ADR-34 UI" (no packet file)
- Handoff file destination and transfer to coordinator: `docs/handoffs/20261202-OR09-provider-settings-ui.md` (worktree)
- Active lock paths / claimed UTC: none
- Autore/role: subagent
- Requested / actual model ID and effort: Sonnet 5.5, effort not exposed
- Escalation / delegation count: none / 0
- Usage metrics: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD: `feature/or-provider-settings`, `C:\source\repos\babbubba\bBasket-or-settings`, start `97fc842`, end = commit adding this file. Not pushed.
- Assigned task, R IDs, gate, owner: OR09 UI of ADR-34; no gate; TASKBOARD/LATEST not touched
- Stato proposto: DONE candidate (no browser/live run)
- Handoff precedenti consultati: OR09-provider-settings-backend
- Spec/ADR e versione consultate: only the backend handoff API contract

## Scope e risultato
- Tabs (`ai-admin-tabs.ts`): Provider (`/admin/ai/provider`), Specialisti (`/admin/ai`, unchanged), Consumi (`/admin/ai/consumi`). Existing routes untouched.
- New `AiProviders` page with one `basket-ai-provider-card` per provider (OpenRouter, llama.cpp/Sparky): enable toggle, URL (OpenRouter default and allowed hosts as hint), write-only API key with explicit keep/replace/remove/useDeployment, host-change warning, save with If-Match (412 reloads), per-code error messages (URL errors on the URL field, key errors on the key field), reset to deploy with inline confirmation (DELETE), state/sources/key presence/last test, "Test connessione" (candidate values when the form is dirty, otherwise saved; 429 message), `apiKeyUnreadable` warning, `applicable` note, post-save notice about `provider_settings_changed` jobs.
- The key signal is cleared before the request is sent; no logging; field only rendered for "replace".
- Specialisti catalog: the Specialisti page loads providers/models on every visit, so it reflects the reset cache; the post-save notice links to it (no cross-page state added).
- Not done: the existing provider list in the Specialisti page is unchanged (it already shows disabled/not_configured reasons).

## Modifiche
`src/frontend/src/app/admin/ai-provider-card.{ts,html,css}`, `ai-providers.ts` (new); `ai-admin-tabs.ts`, `routes.ts`. No backend/generated-client change.

## Test ed evidenze
| Comando | Ambiente | Exit | Esito |
|---|---|---|---|
| `npm run api:check` | Node, src/frontend | 0 | in sync |
| `npm run typecheck` | same | 0 | ok |
| `npm run lint` | same | 0 | ok |
| `npm run build` | same | 0 | ok |
Not run: browser/visual check (light/dark, mobile), unit tests for the card, live calls. Everything is untested against a real backend.

## Blocchi/rischi
- Test endpoint is sent `{url:null, apiKey:null}` when testing saved settings (generated type requires a body); backend treats null members as absent per the contract: verify on first live run.
- Per-field validation derives from the ProblemDetails `code` (RequestFailed carries only status and code).

## Ripresa
Next: visual check in browser (mobile/desktop, dark), merge client/UI worktrees. Do not redo the backend. Checklist: diff reviewed, tests recorded, no secrets, handoff persisted.
