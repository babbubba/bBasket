# Handoff UI08 / stack / subagente

- Timestamp UTC: 2026-12-01T19:07Z.
- Parent session / task packet: coordinatore redesign UI, delega UI08 nella sessione Codex.
- Destinazione: `docs/design/handoffs/UI08-schermate.md` nel worktree `bBasket-ui-c`. Il coordinatore ha ricevuto il riferimento via messaggio.
- Lock: `src/frontend/src/app/{auth/login.*,settings/,catalog/,nutrition/,proposals/,curation/,admin/}` e questo handoff, assegnati dal coordinatore. Orario UTC del claim non esposto.
- Autore: subagente UI08. Modello ed effort effettivi non esposti. Nessuna escalation o subdelega. Metriche di utilizzo NOT AVAILABLE.
- Branch/worktree: `feature/ui-redesign-wc`, `C:\source\repos\babbubba\bBasket-ui-c`. HEAD iniziale `d961300`, commit di implementazione `b396bf7` e `3998ffc`.
- Task: UI08, contributo alla verifica cumulativa UI-G1. Stato proposto REVIEW, verifica integrata PENDING.
- Contesto: `AGENTS.md`, `docs/INDEX.md`, board e LATEST generali in sola lettura, `UI02-wb.md`, `UI-CONVENTIONS.md`, `DESIGN-SYSTEM.md`, §5 catalogo/admin/settings in `UI-UX-REDESIGN-1.0.md` e `mockups/desktop-ai-admin.svg`.

## Scope e risultato

| Criterio | Esito | Evidenza |
| --- | --- | --- |
| Schermate UI08 coerenti con shell e primitive condivise | PASS statico | Sette template con `bb-page-header`, controllo nativo, superfici e token semantici. Le navigazioni interne a flussi e sezioni restano nel contesto. |
| Login con brand in entrambi i temi | PASS statico | Logo light/dark esistenti, form Email/Password con autocomplete, heading e pulsante `Accedi`. Verifica visiva NOT RUN. |
| Impostazioni con stato consenso, revoca e prezzi condivisi | PASS statico | Azioni di autorizzazione e conferma revoca, stato per workspace, dettaglio fonti espandibile e deep link ricevuta preservati. |
| Catalogo, nutrizione, proposte e curatela con i flussi esistenti | PASS statico | Layout e gerarchia aggiornati. Si mantengono ricerca, formati, GTIN, unione, tabelle per base, foto private, proposta, riesame, recupero e relink. |
| Admin AI compatto per specialista | PASS statico | Modello attuale, provider, contratto, selezione da allowlist, salvataggio per riga e reload sul conflitto di versione. Il salvataggio usa l'ETag esistente. |
| Comportamento responsive, contrasto e uso con tastiera | NOT RUN | Impostazioni, form e righe specialista si ridispongono via CSS. Revisione visiva e interattiva a carico della sessione di integrazione. |

## Modifiche

`b396bf7` aggiorna catalogo, nutrizione, proposte e curatela. Il foglio `catalog-ui.css` è importato solo dalle schermate UI08 e riusa i token e i controlli globali. I selettori delle sezioni sono pulsanti `aria-pressed` con navigazione da tastiera nativa. `3998ffc` aggiorna Login, Impostazioni e admin AI. Il consenso è in card reattive in base allo spazio workspace. La lista degli specialisti mostra quale riga sta salvando. Nessuna variazione al contratto API, ai guard o alla sessione. Conservati i nomi usati dal capture per heading, login e ricerca catalogo. Il campo admin ora ha etichetta «Modello consentito» associata allo specialista. Nessuna modifica al tooling, alla board o alla shell globale. Commit con identità `babbubba`.

## Test ed evidenze

| Comando / ID | Ambiente / versione | Exit code | Esito / evidenza |
| --- | --- | --- | --- |
| `node %TEMP%/bbasket-ui08-static.mjs <worktree> <frontend-node_modules>` | Node 26.13.0, Angular compiler 22.3.0, TypeScript 6.0.3 da `bBasket-ui` | 0 | PASS `parseTemplate` e `transpileModule` per sette pagine, heading, selettori login/catalogo, consenso e deep link, riferimenti token CSS. Il controllo non esegue il type-check Angular end-to-end. |
| `git diff --cached --check` per i due commit | Git for Windows / W-C | 0 | PASS |
| Build, smoke browser e acquisizione visiva | Stack UI fake | NOT RUN | Serializzati dal coordinatore. Nessun avvio browser, build o servizio eseguito dal subagente. |

## Blocchi/rischi

La superficie grafica e le interazioni native richiedono la prova in browser. Verificare soprattutto login nei due temi, ricerca catalogo, editor nutrizione a 375 px, selezione e salvataggio admin, opt-in/revoca e aggiornamento fonti. I link di contesto al consenso usano i frammenti `s-Nutrition` e `s-Catalog`; l'eventuale scorrimento dipende dalla shell. Nessuna risorsa personale o X2 usata. Lock di scrittura rilasciato al coordinatore.

## Ripresa

Integrare i commit autorizzati e verificare la build Angular. Eseguire il capture UI fake già preparato nelle dimensioni di riferimento e la prova interattiva dei flussi UI08. Registrare risultati e difetti sulla board UI in qualità di coordinatore. Diff verificato, test registrati, nessun segreto, handoff persistito.
