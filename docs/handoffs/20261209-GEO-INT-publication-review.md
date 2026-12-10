# Handoff GEO-INT-publication-review / review indipendente PR #4 (sospensione della pubblicazione automatica dei prezzi) / subagent

- Timestamp UTC: 2026-12-09 (prima review); 2026-12-10 (ri-review delle correzioni)
- Parent session ID / task packet path: sessione coordinatore GEO (packet nel prompt, nessun file)
- Handoff file destination and transfer to coordinator (source + canonical path): `docs/handoffs/20261209-GEO-INT-publication-review.md` nel worktree `.claude/worktrees/geo-int-publication`, **non committato**; il coordinatore lo integra
- Active lock paths / claimed UTC: nessuno
- Autore/role (coordinator/subagent): subagente revisore indipendente (integrità dei prezzi e sicurezza)
- Requested / actual model ID and effort (Unknown if not exposed), profile, routing reason: richiesto non specificato / effettivo claude-opus-5-5, effort Unknown; review critica
- Escalation (prior attempts, cause, next model) / delegation count: nessuna / 0
- Usage metrics: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD (or uncommitted diff): `feature/geo-int-publication-hold`, HEAD `659a0cc` invariato; file non tracciati: questo handoff e `docs/reviews/20261209-GEO-INT-publication-hold-review.md`
- Assigned task, R IDs, gate, owner: review di sicurezza e integrità dei prezzi della PR #4 (addendum ADR-36, legato a R1/R2/R3); nessun gate; owner coordinatore
- Stato proposto: REVIEW completata. Prima review: **REQUEST CHANGES**. Ri-review del delta `659a0cc..77ddf57`: **APPROVE WITH RESIDUALS** (N1 aperto, media)
- Handoff precedenti consultati: `20261209-GEO-INT-publication-hold.md`
- Spec/ADR e versione consultate: ADR-36 e addendum del 2026-12-09, review 2026-12-08 (R1–R3), analisi 2026-12-09, runbook §13

## Scope e risultato

**Obiettivo:** provare a far diventare pubblico, con l'opzione al default, un importo che il proprietario non ha né inserito né confermato; verificare il comportamento con l'opzione `true`, il default sicuro su compose e release, la UI.

**Non-scope:** codice di prodotto (sola lettura), commenti sulla PR, suite completa.

| Criterio | Esito | Prova |
|---|---|---|
| Nessun importo estratto né attestato diventa pubblico con il default | **FAIL** | F1: svuotare un importo digitato pubblica come `Manual` l'importo estratto (sonda, 2/2). F2: uno sconto estratto cambia il netto pubblicato (sonda; residuo dichiarato) |
| Unico scrittore di fonti e osservazioni, tutti i trigger passano per la stessa valutazione | PASS | lettura e grep su `src/backend` |
| Opzione `true` identica a `eligibility-v2` | PASS | lettura + test PR |
| Default sicuro passato a migrate e api (compose e release) | PASS | lettura dei due compose |
| Isolamento fra workspace e concorrenza dell'endpoint esteso | PASS | lettura (preesistente) + test PR |
| UI non fuorviante, non induce a confermare senza guardare | **FAIL parziale** | F3: il «?» rosso di errore inverte la gravità; F4/F5: testi e dettagli |

Dettaglio completo in `docs/reviews/20261209-GEO-INT-publication-hold-review.md`.

## Modifiche

Nessuna modifica al codice di prodotto. Sono stati creati due file di sonda non tracciati (`tests/bBasket.Api.Tests/ZzPubReviewProbe.cs`, `ZzPubReviewGatingProbe.cs`) e rimossi dopo l'uso; `git status` non mostra altro che i due documenti di questa review.

## Test ed evidenze

| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| `dotnet test tests/bBasket.Api.Tests --filter "FullyQualifiedName~ZzPubReviewProbe.ZzProbe"` (1° tentativo) | .NET 10 SDK locale, Postgres 18.7 `bbasket-pubreview-pg` | 1 | fixture errata (`ck_fragments_origin` con origine `Printed`) | console |
| idem, origine `Manual` | idem | 1 | asserzione sul mercato con filtro di default (lo sconto è `GeneralPromotion`) | console |
| idem, dump di osservazione e mercato | idem | 0 | `Published/Eligible`, comparabile 1,2000 `GeneralPromotion`, visibile al peer con `promo=Any` | console (F2) |
| `dotnet test … --filter "FullyQualifiedName~ZzPubReviewGatingProbe.ZzProbe"` (1° tentativo) | idem | 1 | errore di compilazione (classi duplicate nella copia) | console |
| idem, classi rinominate | idem | 0 | 2/2: `[false,Verified]` e `[true,Conflict]` → `Manual` 1.32, fonte `Published`, osservazione 1,3200 | console (F1) |

Test non eseguiti: suite completa (già verde sullo stesso SHA, 1326/1326); verifica nel browser di F1 e del tema scuro; nessuna chiamata AI. La fixture è sintetica: associazioni e sconto impostati via SQL al posto dell'estrazione.

## Blocchi/rischi

- F1 (ALTA): meccanismo preesistente in `ReceiptDraftLines.ReplaceAsync`/`AfterOwnerSave`, esposizione estesa dalla PR alle righe `Verified`/`NotAssessed`. Contraddice l'addendum e il runbook §13. La correzione proposta è piccola: con un importo svuotato che torna al valore stampato, l'associazione passa a `Unverified`. Servono anche il test d'integrazione e una invariante più forte.
- F2 (MEDIA): sconti estratti nel netto pubblicato. Serve una decisione del committente: residuo accettato oppure trattenere le righe con sconti non attestati.
- F3 (MEDIA, UI): tono del «?» da rendere neutro.
- Container `bbasket-pubreview-pg` fermato (`--rm`). Container della demo e di altri agenti non toccati.

## Ripresa

Prossimo passo: lo sviluppatore corregge F1 in `src/backend/bBasket.Api/Receipts/ReceiptDraftLines.cs` (+ `LineAmountAssociations.AfterOwnerSave`), aggiunge un PostgresTheory nelle due modalità, corregge F3 in `receipt-detail.ts`/`receipt-lines.css` e aggiorna runbook §13 e handoff. Il coordinatore porta F2 al committente. Dopo la correzione serve una nuova review mirata a F1/F3. Non rifare: verifica dei percorsi di scrittura, del default su compose e release e dell'equivalenza con l'opzione `true` (tutto PASS).

Checklist: diff reviewed sì; tests recorded sì; secrets excluded sì; handoff persisted sì (non committato, come richiesto); coordinator notified tramite il report finale.

## Aggiornamento 2026-12-10 — ri-review delle correzioni

- Branch e HEAD: `feature/geo-int-publication-hold` a `2e9f291` (il coordinatore ha committato solo `DECISIONS.md` sopra `77ddf57`). Le modifiche di questa ri-review a questo handoff e al rapporto **non sono committate**.
- Esito: F1, F3, F4, F5 chiusi; F2 chiuso per gli sconti (decisione del committente). Nuovo **N1 (media)**: un `Rounding` contato collegato alla riga prodotto modifica il netto pubblicato. Con l'opzione `false` resta `Published` come prezzo `Regular` (sonda: 3,00 − 1,80 → 1,2000, visibile con il filtro di default), e `sharedPrice` non lo mostra. Dettaglio e correzione proposta nel rapporto, sezione «Ri-review».

| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| Integrità (PR #5) + prezzi, filtro mirato, albero unito `77ddf57` | .NET 10, PostgreSQL 18.7 `bbasket-pubreview-pg` | 0 | 222 superati / 0 falliti / 26 ignorati (difetti noti R1/R2/R3/W1/S*) | console |
| Sonde: `Rounding` e `Discount` di riga con opzione `false` | idem | 0 | `Rounding` → `Published` 1,2000 `Regular`; `Discount` → `DiscountPublicationSuspended` | console (N1, F2) |
| Sonde: stato vecchio F1 + rettifica, opzione `false`/`true` | idem | 0 | sempre `Unverified`/`PendingReview`, 0 osservazioni attive | console (F1) |
| Sonda: `sharedPrice` contro l'osservazione | idem | 1, poi 0 | primo tentativo con fixture incoerente (422); poi `{3.00, 2, piece}` = osservazione 3,0000 × 2 | console (F4) |

Sonde rimosse; container `bbasket-pubreview-pg` rimosso a fine lavoro. Nessuna chiamata AI.

Prossimo passo: lo sviluppatore chiude N1. Con l'opzione `false`, ogni riga prodotto il cui netto dipende da un componente contato della riga diverso dal `Base` va trattenuta (o si confronta `NetAmount` con l'importo mostrato/attestato), e `sharedPrice` va allineato. Serve un PostgresFact con un `Rounding` di riga. In alternativa il committente accetta N1 come residuo e si integra la PR. Non rifare: F1–F5 (chiusi), percorsi di scrittura, default di compose e release.
