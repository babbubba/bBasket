# Handoff GEO-INT-publication-hold-fixes / correzioni della review della PR #4 / subagent

- Timestamp UTC: 2026-12-09
- Parent session ID / task packet path: sessione coordinatore GEO (packet nel messaggio del coordinatore, nessun file)
- Handoff file destination and transfer to coordinator (source + canonical path): `docs/handoffs/20261209-GEO-INT-publication-hold-fixes.md` sul branch `feature/geo-int-publication-hold`
- Active lock paths / claimed UTC: nessuno
- Autore/role (coordinator/subagent): subagente sviluppatore
- Requested / actual model ID and effort (Unknown if not exposed), profile, routing reason: richiesto non specificato / effettivo claude-opus-5-5, effort Unknown; correzioni della review indipendente
- Escalation (prior attempts, cause, next model) / delegation count: nessuna / 0
- Usage metrics: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD (or uncommitted diff): `feature/geo-int-publication-hold` in `.claude/worktrees/geo-int-publication`; start `659a0cc`; end HEAD = commit di questo handoff (vedi `git log`)
- Assigned task, R IDs, gate, owner: correzioni F1–F6 della [review indipendente](../reviews/20261209-GEO-INT-publication-hold-review.md) (REQUEST CHANGES); addendum ADR-36, R1/R2/R3; nessun gate; owner coordinatore
- Stato proposto: REVIEW (correzioni complete e verificate; serve la review mirata a F1/F3 chiesta dal revisore)
- Handoff precedenti consultati: `20261209-GEO-INT-publication-hold.md`, `20261209-GEO-INT-publication-review.md`
- Spec/ADR e versione consultate: ADR-36 con addendum del 2026-12-09, review del 2026-12-09, runbook §13

## Scope e risultato

| Rilievo | Correzione | Prova |
|---|---|---|
| F1 (ALTA) importo svuotato | `AfterOwnerSave` riceve l'importo stampato: svuotare l'importo di una riga `Manual`/`Attested` dà `Unverified` (`NotAssessed` senza importo stampato), in entrambe le modalità. `LineAmountAssociations.Effective` legge come `Unverified` una riga `Manual` senza importo del proprietario e con importo stampato (righe lasciate dalla vecchia regola); la usano proiezione, attestazione, vista, revisione anomalie e salvataggio | PostgresTheory nelle due modalità (`false`+`Verified`, `false`+`Attested`, `true`+`Conflict`, `true`+`Verified`): dopo lo svuotamento la riga è `Unverified` e attestabile, la conferma la tiene `PendingReview`, nessuna osservazione. PostgresFact: una fonte già pubblicata con lo stato vecchio è vista dalla query del runbook e ritirata dal backfill; una bozza con lo stato vecchio è mostrata `Unverified` e salvata `Unverified` |
| Stesso schema altrove | Cercato: quantità (colonna unica, svuotarla dà `QuantityUncertain`), prezzo unitario (`ManualUnitPrice ?? PrintedUnitPrice`: non entra nel calcolo, è salvato nell'osservazione come dato informativo e non è esposto dal mercato), sconti (F2), rettifica (la copia porta associazione e importi: `Effective` vale anche lì), riga duplicata (identità duplicate rifiutate con 422; una riga nuova con importo è la parola del proprietario), cambio di tipo e ritorno (l'associazione dipende solo dall'importo) | lettura del codice |
| Invariante | `AssertOnlyOwnerAmountsPublishedAsync` e il runbook §13 usano la stessa query: l'importo condiviso (`market_comparable_amount`) deve essere uguale all'importo mostrato dalla riga, l'importo deve essere del proprietario (`Manual` con importo del proprietario, oppure `Attested` con riga di audit) e nessuno sconto di riga deve modificarlo | test sopra; query eseguita anche sullo stack isolato (0) |
| F2 sconti | Con `false` ogni riga prodotto con uno sconto di riga resta `PendingReview`/`DiscountPublicationSuspended` (azione: nessuna). Il modello non permette di distinguere uno sconto inserito dal proprietario (gli sconti nascono solo dall'estrazione), quindi sono trattenute tutte. Attestazione non proposta né accettata (409 `price_held_for_discount`). Ledger e conferma invariati; con `true` decisione `eligibility-v2` | unit test della policy (5 casi + sconto di documento); PostgresFact: conferma riconciliata con la fonte trattenuta, 409 senza audit, opzione `true`+backfill la pubblica (GeneralPromotion 1,20), di nuovo `false` disattiva la stessa osservazione e un altro workspace non la vede |
| F3 tono | Marcatore «i» informativo (contorno grigio, testo blu, nessun fondo) e blocco con bordo informativo su fondo neutro; «Importo da verificare» resta ambra | browser: colori calcolati e screenshot a 1440 e 390 px |
| F4 prezzo condiviso | Campo additivo calcolato dal server `sharedPrice` (importo, quantità solo se documentata, unità di vendita) mostrato nel blocco: «Prezzo condiviso dopo la conferma: 1,32 € per 1 pz. Controlla anche quantità e unità.» Senza quantità il testo dice che il prezzo resta privato. Nessuna regola duplicata nel frontend | test d'integrazione (valori del campo), browser |
| F5 diciture | Chip, marcatore e titolo del blocco: «Prezzo condiviso: da confermare». In una bozza già confermata (`Published`/`Superseded`) il blocco dice che serve una rettifica. La vista della revisione pubblicata nel frontend non mostra il blocco delle righe (verificato nel browser) | browser |
| F6 documentazione | Addendum ADR-36 (F1, F2, campi additivi, residui), runbook §13 (importo svuotato, motivo nuovo, query di verifica), handoff precedente corretto («marcatore neutro» era inesatto) | diff |

## Modifiche

Commit su `feature/geo-int-publication-hold` (da `659a0cc`):
- `4c48283` documenti della review e handoff del revisore (controllati: nessun dato personale né credenziale);
- `cf860ae` backend: policy, motivo `DiscountPublicationSuspended`, `Effective`, `DiscountFacts.DiscountedLines`, endpoint di attestazione, vista riga, test;
- `2c9a221` frontend, OpenAPI e SDK;
- `91b0070` addendum ADR-36, runbook §13, correzione dell'handoff precedente;
- questo handoff.

Nessuna migrazione. Modifiche API solo additive (`sharedPriceHeldForDiscount`, `sharedPrice`, schema `ReceiptLineSharedPriceView`; nuovo codice d'errore 409 `price_held_for_discount` sull'endpoint di attestazione, solo con l'opzione `false`).

## Test ed evidenze

| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| `dotnet build src/backend/bBasket.sln -c Release -warnaserror` | .NET 10 SDK locale | 0 | 0 avvisi, 0 errori | console |
| `dotnet test tests/bBasket.Api.Tests -c Release --no-build --filter "…PriceGating…\|…PricePublicationPolicy…\|…EvOpsReview…\|…MarketPrice…\|…PricePublicationOptions…\|…ReceiptAmountIntegrity…"` | PostgreSQL 18.7 usa e getta `bbasket-pubfix-pg` | 0 | 160/160 | console |
| `dotnet test tests/bBasket.Api.Tests -c Release --no-build` (suite completa) | idem | 0 | **1341/1341**, 0 ignorati | console |
| `npm run lint`, `npm run typecheck`, `npm run api:check`, `npm run build` | Node 26.13.0 | 0 ciascuno | ok | console |
| Browser, stack isolato `bbasket-pubfix` (immagini `bbasket-pubfix-*:local`, opzione al default `false`, dati sintetici) | Chromium di sistema via playwright-core | 0 | 1440 e 390 px: marcatore «i» `state-info` (testo blu, nessun fondo) e blocco con bordo blu su fondo neutro; «!» e blocco ambra per la riga `Unverified`; chip «Prezzo condiviso: da confermare» che va a capo invece di essere tagliata; testo del prezzo condiviso; nota della riga con sconto senza blocco di conferma; nessuno scroll orizzontale; attestazione dal foglio a 390 px riuscita | screenshot nello scratchpad (non committati) |
| Query di verifica del runbook §13 sullo stack isolato | idem | 0 | 0 violazioni | console |

Test non eseguiti: lo svuotamento dell'importo percorso nel browser (coperto dai test d'integrazione sulla stessa API usata dall'editor); tema scuro; larghezze 1920/768/375 px in questo giro (375 px verificata nel giro precedente). Nessuna chiamata AI, nessuna foto reale.

## Blocchi/rischi

- La quantità estratta resta fuori dall'attestazione: ora è mostrata nel blocco («Controlla anche quantità e unità»), ma la conferma riguarda l'importo.
- Con l'opzione `false` le righe con sconto non possono entrare nel mercato in alcun modo finché l'opzione resta spenta (scelta fail-closed del coordinatore).
- Al primo deploy, `migrate` ritira anche le eventuali fonti pubblicate con lo stato vecchio di F1 (in entrambe le modalità).
- Il prezzo unitario stampato è salvato nell'osservazione condivisa come dato informativo; non entra nel calcolo e il mercato non lo espone.
- Pulizia: stack `bbasket-pubfix` rimosso con i volumi, immagini `bbasket-pubfix-*:local` rimosse, container `bbasket-pubfix-pg` fermato (`--rm`), segreti e script temporanei dello scratchpad cancellati. Container e immagini della demo e di altri agenti non toccati.

## Ripresa

Prossimo passo (coordinatore): review mirata a F1/F3 (e F2) sul branch, poi integrazione su `dev` secondo WORKFLOW e aggiornamento di TASKBOARD/LATEST. Non rifare: verifica dei percorsi di scrittura, del default su compose e release e dell'equivalenza con l'opzione `true` (PASS nella review).

Checklist: diff reviewed sì; tests recorded sì; secrets excluded sì; handoff persisted sì; coordinator notified tramite il report finale.
