# Evidenza X2 pagamenti — correttezza dei pagamenti e anomalie del footer

- Data 2026-12-01, branch `feature/x2-payments` da `dev` `9654343`, codice `3761a0e`. Intervento circoscritto: nessuna nuova funzionalità, nessun cambio di contratto API o AI.
- Stack isolato `bbasket-x2-live-3761a0e` (account sintetici, Sparky reale, modelli invariati). Dati reali solo nella cartella privata `pipeline-20261201\X2live\`.

## Cause (dai checkpoint del collaudo X2)
- R2: "Ticket 10,00" letto come contante consegnato e "Importo pagato 4,82" come resto → contante 5,18 con resto, somma 10,00 ≠ 14,82, nessun segnale perché il ledger segnalava il difetto solo con pagamenti marcati completi (mai, nelle bozze).
- R5: "Carta di credito 41,66" della sezione "DETTAGLIO FORME DI PAGAMENTO" contata in aggiunta a "Pagamento elettronico 41,66".
- R6: "ENDERED ELET 20,00" del dettaglio contato come carta in aggiunta a "Ticket 20,00".
- R5: 12 `UncitedRow` sulle righe tecniche della ricevuta POS stampata dopo il totale.

## Correzioni (`ReceiptReferenceAssembler`, `ReceiptLedger`, etichette UI)
- Metodo dall'etichetta stampata della riga del pagamento (buono pasto/ticket, elettronico/carta/Satispay, contanti), solo se univoca.
- Contante consegnato con etichetta di buono o elettronico = quel pagamento applicato per intero; resto senza etichetta "RESTO" o senza contante consegnato = "importo pagato" ripetuto, riconosciuto e non contato; resto etichettato senza contante = anomalia `ChangeWithoutTender`.
- Sezione di dettaglio pagamenti: un pagamento letto solo dal dettaglio non è contato se il blocco fiscale ha un pagamento dello stesso metodo e importo (accoppiamento uno a uno per provenienza); un pagamento del dettaglio senza corrispondente è contato. Due pagamenti uguali del blocco fiscale restano due.
- Ledger: con pagamenti incompleti e somma applicata inferiore al dovuto, `IncompletePayments` (avviso, atteso/effettivo) = "quadratura dei pagamenti non verificabile"; eccesso o pagamenti completi discordanti restano `PaymentMismatch`. Nessun pagamento inventato.
- Dopo il totale fiscale nessuna riga è un articolo saltato (`UncitedRow`); un importo non spiegato dopo il totale resta `UncoveredAmount`.

## Test
| Comando | Exit | Esito |
|---|---|---|
| `run-tests.ps1 -Name x2pay` filtro Semantics/Ledger/ReferenceAssembler/Extraction | 0 | 79/79 |
| `npm run lint`, `typecheck`, `build` | 0/0/0 | PASS |
| `run-tests.ps1 -Name x2pay` suite completa (SDK 10.0.404 + PostgreSQL 18.7) | 0 | 430/430 |

Test sintetici nuovi: ticket letto come contante + importo pagato come resto; dettaglio accoppiato e non ricontato; dettaglio senza corrispondente contato con metodo dall'etichetta; due ticket uguali entrambi contati; resto etichettato senza contante; righe POS dopo il totale e importo non spiegato; ledger con difetto e pagamenti incompleti.

## Regressione live (PWA)
| Doc | Pagamenti prima → dopo | Ledger | Altro |
|---|---|---|---|
| R1 bar | contante 80,00 resto 7,20 → invariato | Reconciled | 0 anomalie |
| R2 discount | Card 4,82 + contante con resto (errato) → Card 4,82 + Voucher 10,00 | Reconciled | 0 anomalie, 9 righe, 5 note |
| R3 ipermercato | Voucher 9,78 → invariato | NeedsReview (2 `UncoveredAmount` preesistenti) | invariato |
| R5 discount | Card 41,66 ×2 → Card 41,66 | NeedsReview (riga illeggibile preesistente, scarto 0,01) | `UncitedRow` 12 → 0 |
| R6 DPiù ritagliato | Card 20 + Card 1,92 + Voucher 20 → Voucher 20,00 + Card 1,92 | NeedsReview (2 bibite illeggibili preesistenti) | 9 righe, 4 note |

Invariati: righe, note, importi null, qualità dei box (Detected/Refined/Estimated come nel collaudo X2), resolver v3 (tutte le chiamate valide, stati `NewProposal`). 26 chiamate Sparky tutte `Validated`.

## Residui
- R6: due `DroppedEvent` (contante/resto proposti dal modello su "Importo pagato" con token fuori dalle righe citate) restano visibili come anomalie; nessun effetto sui pagamenti.
- R6/DPiù: valuta non letta (simbolo € solo nell'intestazione di colonna) → issue di ledger `MissingCurrency` preesistente, da completare a mano.
