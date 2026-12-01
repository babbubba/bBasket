# UI taskboard — indipendente dal parser

Owner unico: coordinatore UI. Worker: branch `feature/ui-redesign-w*` in worktree `../bBasket-ui-*`; il coordinatore integra in `feature/ui-redesign`. Baseline frontend (da `dev` 02ac785 + docs UI): lint, typecheck, build exit 0 (2026-12-01). Sessione sospesa su richiesta dell'utente dopo la Fase A parziale.

| ID | Stato | Note |
|---|---|---|
| UI01 | PARTIAL | `styles.css` con token light/dark, alias legacy, focus, `.num`, theme-color. Mancano Inter self-host, verifica contrasti reali. |
| UI02 | IN_PROGRESS (W-B) | Asset in `public/brand`, `favicon.svg`, icone PNG e `build-brand-assets.mjs` presenti nel worktree `bBasket-ui-b`; verificare se committati (vedi UI-HANDOFF). |
| UI03 | TODO | Shell non iniziata (`app.html/app.ts/home.html` invariati). |
| UI04 | PARTIAL | Primitive CSS globali (`.btn`, `.field`, `.badge`, `.card`, `.toolbar`, `.table`). Mancano `shared/ui` (page-header, empty-state, status-badge) e `UI-CONVENTIONS.md`. |
| UI05 | TODO | Dashboard/scontrini/acquisizione |
| UI06 | TODO | Editor/review/evidence |
| UI07 | TODO | Spesa e prezzi |
| UI08 | TODO | Catalogo, proposte, nutrizione, curatela, admin, login/settings |
| UI09 | TODO | Mobile/PWA/Android |
| UI10 | TODO | Regressioni, review visiva e consegna |
| UI-STACK | PARTIAL | Script `tests/smoke/ui/Start-UiStack.ps1`, `Stop-UiStack.ps1`, `compose.ui.yaml` scritti ma MAI eseguiti. Mancano `seed-ui-data.mjs`, `capture-ui-shots.mjs`, screenshot. Nessuna risorsa Docker creata. |
| UI-G1 | PENDING | Accettazione umana; non altera G0–G6 |

Aggiornare solo qui. Merge dev differito fino al termine del parser e coordinamento esplicito.
