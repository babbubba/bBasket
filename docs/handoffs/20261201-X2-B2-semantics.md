# Handoff 20261201 / X2-B2 / subagent (implementazione semantica e integrita' contabile)

- Branch/worktree: `feature/x2-b-semantics` (`bBasket-x2b`), base `05b0758`. Commit: vedi sotto. Autore/role: subagente implementazione. Sessione interrotta dal coordinatore (quota): stato REVIEW parziale.
- Dati grezzi del replay live (privati, fuori Git): `%LOCALAPPDATA%\bBasket\private\pipeline-20261201\B2\` (tre chiamate registrate; sonda `B2\repl\Probe`).

## Fatto
- **Contratto `receipt-interpret-v5`** (`Ai/Schemas/receipt-interpret-v5.json`, istruzioni in `AiContracts.Receipt`; v3/v4 immutati, pin = versione corrente del codice): facts come oggetto a chiavi obbligatorie (merchant, legalName, vatNumber, address, date, time, number, currency, total), evento `Note` con `parent`, una riga fisica = un evento, riga illeggibile = `Item` con importo null, contante mai `AppliedPayment`, `Voucher`/`Card`. `AiReceiptReferences.Facts` legge sia l'oggetto v5 sia l'array v3/v4 (`AiReceiptFactsJsonConverter`). Modifica minima a `FakeAiProvider` (`AiProviders.cs`): risposta di default dell'estrattore nella forma v5 (annotata su richiesta del coordinatore).
- **Prepare/Prompt**: righe `TableRow`/`TableHeader` presentate con celle separate da " | " (celle vuote visibili) e `role` ("header"/"row"); righe `Text` invariate (funziona anche per regioni `list` senza celle). `Quality` -> `BoxQuality` su frammento wire/checkpoint e su `ReceiptFieldEvidence.BoxQuality` (rawText per frammento; evidenze di intestazione per lookup box+testo).
- **Assembler** (`ReceiptReferenceAssembler`): riga d'acquisto con importo illeggibile/mancante/token non valido = riga con importo null + anomalia `UnreadAmount` (citazione doppia dello stesso frammento = `DroppedEvent`); copertura per token money dei frammenti citati (`UncoveredAmount/UnusedAmountInCitedRows`, esenzione quantita' x prezzo unitario); riga tabella/`list` non citata con cifre o aliquota e senza money = `UncitedRow`; `Note` associate al parent (validato per ordine di stampa) con fallback alla riga accettata precedente senza pagamento/sconto/totale in mezzo (`AnnotationUnlinked` altrimenti); annotazione con importo = anomalia `AmountOnAnnotationRow`; `Discount` non negativo = `DroppedEvent/DiscountAmountNotNegative`; ragione sociale, P.IVA (dal token stampato, zeri iniziali, >= 8 cifre), indirizzo da tutti i frammenti citati (uniti da uno spazio); totale assente resta null con `MissingFact:Total` (mai ricostruito); `MissingFact:Date|Merchant`; `CashAppliedPaymentIgnored`, `RepeatedPaymentAmount` (segnalato, non deduplicato). Nessuna deduplica per testo/prezzo.
- **Wire mapper/mapper**: `AnnotationFragmentIds` (additivo) -> frammenti `Informational`; nome esercente = insegna (ragione sociale solo come fallback), `ReceiptReviewDetails.MerchantLegalName` e `LineAnnotations` (additivi, nessuna migrazione EF); indirizzo multi-frammento supportato dall'evidenza.
- **Ledger**: `PaymentMismatch` anche con pagamenti incompleti quando la somma applicata supera il dovuto (`PaymentKind.Voucher` esisteva gia').
- **API/UI**: `ReceiptDraftView.Payments` (riuso `ReceiptPaymentView`); `ReadAsync` rimappa `LineAnnotations` per identita' di riga; OpenAPI (`api-v1.json`, `servers` invariata) e client rigenerati. `receipt-detail`: tutti i dati di intestazione (insegna, ragione sociale, P.IVA, indirizzo, data, ora, numero, totale, valuta) nel pannello principale con marcatori "Non letto", pagamenti (bozza e pubblicato), totale ricostruito dai pagamenti mostrato separato e marcato, annotazioni sotto la riga (gruppo "Altre voci" aperto se ce ne sono), etichette per le nuove anomalie/avvisi.
- **Date non visibili all'utente**: NON riprodotto. La data era gia' nel pannello principale (`<input type="date">`); l'API restituisce `purchaseDate`. Ipotesi non provata: build PWA datata servita dal service worker o resa dell'input date sul dispositivo. Non verificabile senza toccare l'installazione personale.

## Test ed evidenze
| Comando | Esito |
|---|---|
| `run-tests.ps1 -Name x2b` (suite completa, dopo i 2 commit) | exit 0, 357/357 (baseline 335 + nuovi), ultimo esito noto |
| `npm run lint`, `typecheck`, `build`, `api:check` (in `src/frontend`) | tutti exit 0 |
| Dopo l'ultima modifica (`DroppedField Total` senza token non prende piu' un importo di riga come "importo stampato", `ReceiptReferenceAssembler.cs`) | solo build della sonda; **suite NON rieseguita** |

Test nuovi: `ReceiptSemanticsTests` (righe identiche + annotazioni, due frammenti identici in un evento, annotazione con importo, sconto positivo, importi illeggibili `0,`/`0,0`/mancante + riga saltata, regioni `list`, totale assente, totale su riga pagamento, intestazione banner/ragione sociale/P.IVA/indirizzo a due righe, P.IVA corta, pagamenti con dettaglio footer Info vs AppliedPayment, contante+resto forma R1, sconto forma R3, presentazione celle/ruoli, facts oggetto/array), `ReceiptLedgerTests` (eccesso pagamenti, riga senza importo), `ReceiptExtractionTests` end-to-end con fixture (insegna/ragione sociale/P.IVA/indirizzo, pagamenti nella bozza, annotazioni, `boxQuality`), `AiHarnessTests` (v5, v3/v4 invariati).

### Replay live (Qwen3.5-35B-A3B, contratto v5 reale, T=0, 3 chiamate di 10 ammesse)
| # | Evidenza | Token in/out | Durata | Esito |
|---|---|---|---|---|
| 1 | tabella fisica simulata con celle/ruoli (13 righe, bibite `0,`) | 2425/1635 | 27,7 s | 9 articoli, 4 note associate, header completo, Voucher 20,00 + Card 1,92, footer Info (no doppio conteggio), totale null con `MissingFact:Total`, 2 `UnreadAmount` (bibite) |
| 2 | stessa tabella come regione `list` (Role Text, senza celle) | 2337/1630 | 27,2 s | identico alla 1 |
| 3 | R1 (bar, contanti+resto) | 1772/716 | 12,3 s | 3 righe = totale, Cash 72,80 consegnato 80,00 resto 7,20, 0 anomalie, 0 warning |

Non eseguiti: R3 (sconto), R6/frammenti attuali (evidenza A). Il rischio R3 (2 `UncoveredAmount` su righe footer, handoff fase 1) resta da misurare con il codice finale; R6 attuale (prezzo `0,0`/bibita fusa con intestazione) copre il caso di trascrizione non corretta e non e' stato rieseguito.

## Incompleto / rischi
- Suite non rieseguita dopo l'ultima modifica di una riga nell'assembler (rischio basso: i casi con token nominato restano invariati).
- Replay R3 e R6 mancanti; n = 1 per scontrino, nessuna validazione statistica.
- Etichetta del pagamento (nome del portafoglio/ticket) non conservata (servirebbe migrazione): la vista mostra solo il tipo.
- `StoreResolver` (non toccato) fa match esatto del nome: con v5 il nome e' l'insegna; verificare l'aggancio catena sul resolver v3 dell'altro agente.
- Verifica visiva della PWA non eseguita (solo `build`/`typecheck`/`lint`).

## Prossimi passi atomici
1. `run-tests.ps1 -Name x2b` completo dopo il merge con `origin/feature/x2-acquisition-fixes` (include X2-A2).
2. Replay live R3 e R6 con la sonda `B2\repl\Probe` (`call r3 <tag>`, `call r6 <tag>`), poi registrare in `B2\`.
3. Smoke visivo di `receipt-detail` su bozza con annotazioni e pagamenti.
