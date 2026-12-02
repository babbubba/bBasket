# Handoff Unknown / OR-ui-fixes / subagent

- Timestamp UTC: 2026-12-02
- Parent session ID / task packet path: prompt del coordinatore (difetti da verifica browser)
- Handoff file destination: docs/handoffs/20261202-OR-ui-fixes.md (worktree bBasket-or-uifix)
- Active lock paths / claimed UTC: none
- Autore/role: subagent
- Requested / actual model ID and effort: Unknown
- Escalation / delegation count: none / 0
- Usage metrics: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD: feature/or-ui-fixes, start 71faf9b, end = commit di questo handoff
- Assigned task, R IDs, gate, owner: correzioni UI/nginx OpenRouter, nessun gate
- Stato proposto: REVIEW
- Handoff precedenti consultati: none
- Spec/ADR e versione consultate: none

## Scope e risultato
1. nginx: aggiunte `admin/ai/provider` e `admin/ai/consumi` all'allowlist SPA (routes.ts non ha altre route mancanti né parametriche). Nessun test/smoke nginx esistente trovato nei file citati.
2. Specialisti: con `reason=model_discovery_unavailable` badge "Catalogo non raggiungibile" (warning) al posto di "Disponibile"; select modelli con messaggio dedicato.
3. Card provider: (a) messaggio host non consentito dipendente da `allowedHosts`/provider; (b) esito test svuotato dopo Salva; (c) avviso cambio host solo se esiste una chiave (hasApiKey o sorgente deploy); (d) `aria-label` italiano sui radio chiave.

## Modifiche
deploy/local/nginx.conf; src/frontend/src/app/admin/ai-admin.{ts,html}, ai-provider-card.{ts,html}. Nessuna modifica API/backend.

## Test ed evidenze
| Comando | Ambiente | Exit | Esito | Evidenza |
|---|---|---|---|---|
| npm run typecheck / lint / build | node 26, frontend | 0 | PASS | output pulito |
| npm run api:check | frontend | 0 | PASS | generazione OK |
| nginx -t | - | - | NOT RUN | immagine nginx:alpine non presente localmente, non scaricata |
Nessun test visuale/browser rieseguito.

## Blocchi/rischi
Config nginx non validata con `nginx -t`; la modifica è solo un'estensione della regex. Il caso (c) considera "chiave del deploy" `apiKeySource === 'deployment'`: verificare nel browser.

## Ripresa
Rieseguire `nginx -t` e verifica browser dei deep link. Il coordinatore aggiorna board/LATEST.
