# EV — review dei round 4 e 5 (read-only) su `b3f71b1..89872e3`

Verdetto: **APPROVE** (persistito dal coordinatore; revisore read-only).
Test: suite non-DB su 89872e3 → exit 0, 853 superati, 153 ignorati; sonde dei round 1-3 senza regressioni (P1-P5 ora tutte verdi; restano solo i casi noti o accettati); nuove sonde Q1-Q5 in una copia esterna al repository. Suite completa con DB eseguita dal coordinatore su 89872e3: exit 0, 1005 superati, 0 falliti, 1 ignorato. Replay offline delle due risposte reali dell'interprete (catturate il 5 dicembre con autorizzazione): qwen3-vl → ricevuta riconciliata, 9/9 righe `Verified` sulla propria riga, totale verificato da etichetta adottata; qwen3.6 → 9/9 righe `Verified`, totale verificato, revisione per `PaymentMismatch` (pagamento contato due volte dall'interprete, intercettato dal ledger).

## Stato
- m1 CLOSED: etichette adottate in un pre-pass prima della classificazione dei pagamenti (resto, buono pasto, metodo).
- m2 CLOSED: articolo citato come pagamento o totale → nessuna adozione, anomalia `UncitedRow`.
- Round 5: la doppia conferma (righe e pagamenti citati) consente l'adozione oltre una riga riepilogo non citata; eventi Unknown o senza importo leggibile la disattivano.

## Minor
- n1 residuo silenzioso (preesistente dal round 3): box dell'ultimo articolo citato come totale con il vero totale assente dall'evidenza → articolo assorbito senza anomalia. Documentato in ADR-36 come rischio accettato insieme al caso pagamento senza totale.
- n2 diagnostica: con la doppia conferma la descrizione dell'articolo è coperta come etichetta; resta l'anomalia sul vero totale e la ricevuta va in revisione, ma la riga persa non è indicata. Mitigazione aritmetica possibile (importo non coperto dopo il totale maggiore del totale dichiarato → nessuna conferma): non applicata, follow-up.

## Nit
`purchaseEnd` considera solo Item, Service, Deposit e Return.
