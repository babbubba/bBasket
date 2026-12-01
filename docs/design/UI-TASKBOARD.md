# UI taskboard — indipendente dal parser

Owner unico: coordinatore UI. Worker: branch `feature/ui-redesign-w*` in worktree `../bBasket-ui-*`; il coordinatore integra in `feature/ui-redesign`. Baseline frontend (da `dev` 02ac785 + docs UI): lint, typecheck, build exit 0 (2026-12-01). Sessione sospesa su richiesta dell'utente dopo la Fase A parziale.

| ID | Stato | Note |
|---|---|---|
| UI01 | REVIEW | `2bf2ee6`, Inter 4.1 + OFL, contrasti numerici, lint/typecheck exit 0. Resa in browser da verificare. |
| UI02 | IN_PROGRESS | Owner brand, `bBasket-ui-b`. Tavola di controllo, varianti e derivati PWA/Android di `56eb48a`. |
| UI03 | REVIEW | `2bf2ee6`, shell desktop/tablet/mobile, Account e tema, lint/typecheck exit 0. Flussi browser dopo UI05. |
| UI04 | REVIEW | `2bf2ee6`, componenti `shared/ui` e `UI-CONVENTIONS.md`, lint/typecheck exit 0. Adozione e verifica visiva in corso. |
| UI05 | IN_PROGRESS | Owner fondazioni, `bBasket-ui-a`. Panoramica, scontrini e acquisizione. |
| UI06 | TODO | Editor/review/evidence |
| UI07 | TODO | Spesa e prezzi |
| UI08 | TODO | Catalogo, proposte, nutrizione, curatela, admin, login/settings |
| UI09 | TODO | Mobile/PWA/Android |
| UI10 | TODO | Regressioni, review visiva e consegna |
| UI-STACK | REVIEW | `c94c4f4` e `a944711`, parse PowerShell, check Node e Compose config passati. Avvio, seed e catture runtime da eseguire. |
| UI-G1 | PENDING | Accettazione umana; non altera G0–G6 |

Aggiornare solo qui. Merge dev differito fino al termine del parser e coordinamento esplicito.
