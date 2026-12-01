# Handoff UI07 · Spesa, storico e prezzi osservati

- **Timestamp UTC** 2026-12-01 19:00 UTC.
- **Sessione e assegnazione** coordinatore UI, pacchetto della Fase B UI07, owner W-A.
- **Destinazione** questo handoff, da integrare nel ramo `feature/ui-redesign` insieme al commit applicativo. Coordinatore avvisato in chat.
- **Ownership** `src/frontend/src/app/prices/` e questo handoff. Lock rilasciato alla consegna.
- **Ruolo, modello e uso** subagente. ID/effort effettivi e metriche non esposti. Nessuna escalation o delega.
- **Ramo e worktree** `feature/ui-redesign-wa` in `C:/source/repos/babbubba/bBasket-ui-a`. Base `df6d867`, albero iniziale pulito. Commit applicativo `ea60180`, seguito dal commit di questo handoff.
- **Task e gate** UI07. Stato proposto REVIEW, UI-G1 da verificare.
- **Riferimenti** [piano redesign](../UI-UX-REDESIGN-1.0.md) § 5, [convenzioni UI](../UI-CONVENTIONS.md), [mockup spesa](../mockups/desktop-spending.svg), [mockup prezzi osservati](../mockups/desktop-price-comparison.svg).

## Scope e risultato

| Criterio | Stato | Evidenza |
|---|---|---|
| Spesa e filtri coerenti | PASS statico | KPI dai totali confermati dell’API, periodo applicato in chiaro, quadratura e copertura pagamenti mantenute, riepilogo per insegna/punto vendita. |
| Storico acquisti | REVIEW | Tabella desktop, card mobile, filtri esistenti, importi e formati registrati al tempo dell’acquisto, badge resi e link allo scontrino privato. |
| Prezzi osservati | REVIEW | Ricerca catalogo progressiva, tabella e card, prezzi con valuta e base, condizioni di confronto e ordinamento esistenti. Accesso contestuale alle impostazioni di condivisione. |
| Query, scope e formati | PASS statico | Contratti e chiamate API invariati. Valute e basi restano distinte. Helper `price` ancora esportato e invariato. |
| Build, smoke e verifica visiva | NOT RUN | Vincolo risorse, verifiche demandate al coordinatore. |

## Modifiche

- Le tre viste usano `PageHeader`, `EmptyState` e, dove utile, `StatusBadge`. La shell fornisce la navigazione globale. CSS prezzi autonomo, senza importare i CSS di receipt e catalogo.
- `spending.ts/html` espongono l’intervallo dell’ultima risposta valida e visualizzano le metriche canoniche per valuta, insieme al dettaglio per insegna e negozio. La query periodo conserva i campi `from` e `to`; le selezioni esistenti continuano a usare i raggruppamenti restituiti.
- `personal-prices.ts/html` e `market.ts/html` riusano i medesimi template dei dati per tabella e card. Query, paginazione, ordinamento, filtri per formato, hint sulla comparabilità, basi, formati storici e trattamento promozioni conservati.
- `prices.css` usa token semantici, colonne numeriche tabulari e filtri su più righe. Le card sostituiscono la tabella sotto 768 px. `price-display.ts`, route, autorizzazioni, ledger, API e parser fuori diff.

## Test ed evidenze

| Comando o controllo | Ambiente | Exit code | Risultato |
|---|---|---:|---|
| `node --max-old-space-size=96 "$env:TEMP/bbasket-inter-b12fcdb180044638be434bc67e9db109/check-bbasket-ui07.mjs"` dal worktree W-A | Windows, Node 26.13.0, TypeScript, Angular compiler e PostCSS già installati | 0 | Sintassi dei tre sorgenti TS, dei tre template Angular e del CSS. Verificati presenza tabella/card, deep link storico, export `price` e selettori «Nome», «Cerca», «Mostra prezzi», «Osservazioni». |
| `git diff --cached --check` | Windows, worktree W-A | 0 | Diff applicativo. |
| Lint, typecheck completo, build, browser e stack | Memoria limitata durante X2 | — | NOT RUN. Nessuno stack modificato, nessuna chiamata a Sparky. |

## Blocchi e rischi

- Il riepilogo spesa restituisce una singola finestra temporale con gruppi per insegna/negozio. La pagina usa quei gruppi per il dettaglio del periodo; l’andamento tra mesi è già disponibile nella Panoramica UI05.
- Da verificare in browser il caricamento con i filtri di default, assenza di overflow e leggibilità dei dettagli nelle card, paginazione dello storico e del mercato, condizione di comparabilità, ordinamento e conservazione della base/valuta selezionata.

## Ripresa

Integrare `ea60180` e questo handoff. Controllare le viste `/spesa`, `/acquisti` e `/mercato` nello stack fake con dati sintetici e default esistenti. Confermare i selettori di cattura e l’adattamento su desktop, tablet e mobile. Diff controllato, nessun segreto, handoff persistito e coordinatore notificato. Board e checkpoint restano al coordinatore.
