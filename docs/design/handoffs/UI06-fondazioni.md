# Handoff UI06 · Editor revisione scontrino

- **Timestamp UTC** 2026-12-01 19:14 UTC.
- **Sessione e assegnazione** coordinatore UI, pacchetto della Fase B UI06, owner W-A.
- **Destinazione** questo handoff, insieme al commit applicativo sul ramo UI. Coordinatore avvisato in chat.
- **Ownership** `receipt-detail.ts`, `receipt-detail.html`, `receipt-detail.css` e questo handoff. Lock rilasciato alla consegna.
- **Ruolo, modello e uso** subagente. ID/effort effettivi e metriche non esposti. Nessuna escalation o delega.
- **Ramo e worktree** `feature/ui-redesign-wa` in `C:/source/repos/babbubba/bBasket-ui-a`. Inizio `c1cfd63`, albero pulito. Commit applicativo `8a57953`, seguito dal commit dell’handoff.
- **Task e gate** UI06. Stato proposto REVIEW sul ramo UI, UI-G1 da verificare.
- **Riferimenti** [piano redesign](../UI-UX-REDESIGN-1.0.md) § 5, [convenzioni UI](../UI-CONVENTIONS.md), mockup review [desktop chiaro](../mockups/desktop-receipt-review-light.svg), [desktop scuro](../mockups/desktop-receipt-review.svg) e [mobile](../mockups/mobile-receipt-review.svg).

## Scope e risultato

| Criterio | Stato | Evidenza |
|---|---|---|
| Foto originale e quadratura accessibili durante la review | REVIEW | Split desktop 42% iniziale, slider 30–62%, pannello immagine e quadratura sticky, dialog a schermo intero su tablet/mobile. Un’istanza evidence per vista, selezione verso Articoli, riquadri disattivabili e trattamento distinto di quelli stimati. |
| Anomalie, Articoli, Dati e Pagamenti | PASS statico | Tab con attributi ARIA e frecce/Home/End. I pannelli mantengono i form montati. La scelta iniziale si stabilizza per bozza quando termina il caricamento. Link contestuali a righe, campi e pagamenti. |
| Salvataggio, conferma e versioni | PASS statico | Footer sticky con guida contestuale. Pulsanti, condizioni, attestazione e motivo scostamento preservati. Pubblicato e storico restano read-only. |
| Azioni e logica dominio | PASS statico | Conservati binding e metodi esistenti, evidenza, risoluzione e gestione duplicati. Nessun cambio a polling, chiamate, API, ledger, editing models o policy. |
| Build, smoke e verifica visiva | NOT RUN | Chiusura controllata, vincolo risorse, integrazione futura con X2. |

## Modifiche

- `receipt-detail.html` riorganizza la review intorno a quadratura, schede, originale e footer. Dati del pagamento mostrati dalle risposte disponibili. La bozza espone totale applicato e segnalazioni, la revisione espone i pagamenti già inclusi nell’API.
- `receipt-detail.ts` aggiunge solo stato e dispatch di presentazione. La selezione da evidence apre il pannello Articoli prima di eseguire il focus/scroll esistente. L’apertura mobile mantiene la stessa istanza originale. `receipt-detail.css` è locale al componente; gli override dei riquadri sono limitati all’evidence dell’editor.
- Il pannello conferma mantiene attestazione e motivo disponibili a prescindere dalla scheda attiva. Le azioni per versione e ciclo di vita, confronto bozza e gli handler sono gli stessi.

## Test ed evidenze

| Comando o controllo | Ambiente | Exit code | Risultato |
|---|---|---:|---|
| `node --max-old-space-size=96 "$env:TEMP/bbasket-inter-b12fcdb180044638be434bc67e9db109/check-bbasket-ui06.mjs"` dal worktree W-A | Windows, Node 26.13.0 e tool Angular/TS/PostCSS locali | 0 | Sintassi, 53 binding di input/azioni preservati, 4 pannelli nascosti via `hidden`, selezione evidence e slider. Otto metodi (load, loadDraft, poll, save, confirm, resolveDuplicate, applyAction, run) identici alla baseline salvo newline. |
| `git diff --cached --check` | Windows, worktree W-A | 0 | Diff applicativo. |
| `git merge-base HEAD <ref-x2>` e `git diff --name-only <base>..<ref-x2> -- <path editor>` | Windows, riferimenti locali e remoti già disponibili | 0 | Base comune `02ac785`. Overlap sotto. |
| Build, lint, typecheck completo, browser e stack | Memoria limitata durante X2 | — | NOT RUN. Nessuno stack modificato e nessuna chiamata a Sparky. |

## Blocchi e rischi

- Overlap su `receipt-detail.ts/html` confermato con `feature/x2-acquisition-fixes`, `feature/x2-payments`, `origin/feature/x2-c-geometry-resolver` e `origin/feature/x2-payments`. `origin/feature/x2-b-semantics` modifica `receipt-detail.html`. Coordinare manualmente dopo la review e preservare la logica X2. L’editor resta sul ramo UI durante la chiusura.
- La verifica effettiva di dialog su mobile, focus, frecce, resize, zoom, corrispondenza riquadri, overflow, sticky e tastiera richiede browser. L’editor di bozza non introduce modifiche ai pagamenti che il contratto di questo ramo non espone.
- Adeguare lo smoke prima di eseguirlo. `editHeader` apre la scheda «Dati scontrino», `addLine` apre «Articoli», in caso di duplicato aprire «Anomalie» se non già selezionata. Prima del test rettifica su Totale stampato selezionare «Dati scontrino». I campi secondari si aprono da «Altri dati stampati»; confronto della bozza, azioni ciclo di vita e attestazione sono fuori dai tab.
- Sul viewport mobile e per la lettura del blob pubblicato, aprire «Apri foto originale» prima di accedere alla foto o allo zoom. Chiudere «Chiudi foto originale» prima di tornare ai controlli dell’editor. Il test desktop del riquadro continua a selezionare direttamente «Articoli» e il campo associato.

## Ripresa

Verificare il ramo UI con build/lint/typecheck e smoke adattato nello stack fake. Prima di conciliare con X2, riesaminare i tre file del commit applicativo e l’overlap per ramo, poi ripetere i test su bozza, pubblicato/storico e foto. Diff controllato, nessun segreto, handoff persistito e coordinatore notificato. Board e checkpoint restano al coordinatore.
