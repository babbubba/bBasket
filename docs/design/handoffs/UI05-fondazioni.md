# Handoff UI05 · Panoramica, scontrini e acquisizione

- **Timestamp UTC** 2026-12-01 18:53 UTC.
- **Sessione e assegnazione** coordinatore UI, pacchetto della Fase B UI05, owner W-A.
- **Destinazione** questo handoff, da integrare nel ramo `feature/ui-redesign` insieme al commit applicativo. Coordinatore avvisato in chat.
- **Ownership** `home.ts`, `home.html`, `home.css`, `receipt-capture.ts`, `receipt-capture.html`; rilasciata alla consegna.
- **Ruolo, modello e uso** subagente. ID/effort effettivi e metriche non esposti. Nessuna escalation o delega.
- **Ramo e worktree** `feature/ui-redesign-wa` in `C:/source/repos/babbubba/bBasket-ui-a`. Base `10cb48e`, worktree iniziale pulito. Commit applicativo `680eba9`, seguito dal commit di questo handoff.
- **Task e gate** UI05. Stato proposto REVIEW, UI-G1 da verificare.
- **Riferimenti** [piano redesign](../UI-UX-REDESIGN-1.0.md) § 5, [convenzioni UI](../UI-CONVENTIONS.md), [handoff fondazioni](UI01-03-04-fondazioni.md), mockup [desktop dashboard](../mockups/desktop-dashboard.svg), [desktop scontrini](../mockups/desktop-receipts-light.svg) e [mobile dashboard](../mockups/mobile-dashboard.svg).

## Scope e risultato

| Criterio | Stato | Evidenza |
|---|---|---|
| Panoramica con dati canonici | PASS statico | `getSpendingSummary` aggrega revisioni attive pubblicate. Panoramica mostra totale dichiarato e conteggio del mese fino a oggi, confronto con il mese precedente e separazione per valuta. I recenti sono al massimo cinque scontrini, ordinati dal servizio per creazione. |
| Elenco desktop e mobile | REVIEW | Tabella e card con esercente, data, stato e link al dettaglio. Paginazione a cursore con 20 scontrini per pagina, retry in caso di errore. |
| Acquisizione foto e manuale | REVIEW | Le azioni esistenti sono disponibili dalla Panoramica e dall’elenco. `/?vista=acquisisci` istanzia `ReceiptCapture` anche da Scansiona. Comportamento di camera, file, riordino, anteprima, stato, invio AI/manuale, retry e annullamento conservato. |
| Deep link e accesso | PASS statico | `/?scontrino=…&job=…` conserva la precedenza e la gestione del componente di dettaglio. Liste e azioni private richiedono workspace; autorizzazioni server e route guard conservate. La navigazione globale è nella shell. |
| Build, smoke, verifica visiva | NOT RUN | Vincolo risorse, verifiche demandate al coordinatore. |

## Modifiche

- `home.ts` coordina le viste Panoramica, elenco, acquisizione e dettaglio, mantenendo i contratti `vista`, `scontrino` e `job`. Disattiva le letture quando cambia vista o workspace, separa retry della lista da riepilogo ed evita che il completamento manuale sovrascriva una vista diversa.
- `home.html` e `home.css` usano primitive condivise, componenti semantici, importi tabulari, date con locale italiano e layout adattivo. Il riepilogo riutilizza `price` da `prices/price-display.ts`. Un errore del mese precedente lascia visibili i totali correnti.
- `receipt-capture.ts/html` aggiornano UI e controlli usando token, `PageHeader` e Ionicons. Le chiamate di caricamento, completamento e cancellazione e le relative condizioni restano quelle esistenti. `receipts.css`, editor, client, API e shell fuori diff.

## Test ed evidenze

| Comando o controllo | Ambiente | Exit code | Risultato |
|---|---|---:|---|
| `node --max-old-space-size=128 "$env:TEMP/bbasket-inter-b12fcdb180044638be434bc67e9db109/check-bbasket-ui05.mjs"` dal worktree W-A | Windows, Node 26.13.0, TypeScript 6.0.3 e Angular compiler 22.3.0 locali | 0 | Sintassi TS e parsing Angular per Home e ReceiptCapture, esportazioni Ionicons, presenza statica dei selettori smoke e assenza di logout/nav duplicati in Home. |
| `git diff --cached --check` | Windows, worktree W-A | 0 | Diff applicativo. |
| Build, lint e typecheck completi, browser e stack | Memoria limitata durante X2 | — | NOT RUN. Nessuno stack modificato, nessuna chiamata a Sparky. |

Lo smoke può ancora trovare «I miei scontrini» come H2 nella Panoramica e come H1 nell’elenco. Conservati «Acquisisci foto», «Inserisci a mano», «← Scontrini», «Sposta pagina … prima», «Carica ed estrai», `.capture-grid img` e gli input file. Dopo l’accesso il nome H1 è «Panoramica». Tema ed Esci sono nel menu Account della shell.

## Blocchi e rischi

- `GET /api/v1/receipts` espone cursori, puntatori pubblicato/bozza, data ed esercente. I risultati sono ordinati per creazione. Il contratto non ha importo o job per riga, ricerca/filtri globali o conteggio aggregato bozze. Questi elementi sono omessi; stato di elaborazione ed errore del job rimangono nel dettaglio.
- Il confronto usa il mese precedente intero e il mese corrente fino alla data indicata, nel calendario locale del browser. Le valute sono mostrate separatamente e non sommate. La lista dei recenti rappresenta gli ultimi aggiunti, indipendentemente dallo stato.
- Da verificare in browser la navigazione da Scansiona, il ritorno/back da cattura e dettaglio, la paginazione, l’overflow e i casi fonte dati vuota/errore, grant workspace e input camera mobile.

## Ripresa

Integrare `680eba9` e questo handoff. Eseguire i controlli npm in serie, poi smoke fake e screenshot sulle tre larghezze concordate. Verificare che UI06 preservi il link contestuale «← Scontrini» e che il modulo prezzi mantenga l’export `price`. Diff controllato, nessun segreto, handoff persistito e coordinatore notificato. Board e checkpoint restano al coordinatore.
