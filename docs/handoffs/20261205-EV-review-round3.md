# EV — review del round 3 (read-only) su `ad7f46b..70efd25`

Verdetto: **APPROVE WITH CHANGES** (tutti minor; persistito dal coordinatore, revisore read-only).
Test: suite non-DB su 70efd25 → exit 0, 842 superati, 153 ignorati; sonde dei round 1-2 senza regressioni (falliscono solo i casi già noti o accettati); nuove sonde `ZzReviewProbes3` in una copia esterna al repository. Suite completa con DB eseguita dal coordinatore su 70efd25: exit 0, 994 superati, 0 falliti, 1 ignorato.

## Contesto
Un replay live autorizzato (2 chiamate, interprete `openai/gpt-oss-120b` su trascrizioni registrate, codice 7357c4f) ha mostrato un falso positivo: il totale citato con il solo box dell'importo, con l'etichetta in un box separato sulla stessa riga non citata, veniva scartato come `Conflict`. Il round 3 adotta l'unica etichetta non citata e senza importi sulla riga visiva (warning `LabelFromVisualRow`); negli altri casi il totale o il pagamento resta `Unverified` e viene tenuto. Replay offline della risposta reale su 70efd25: ricevuta riconciliata, 9/9 righe `Verified` sulla propria riga stampata.

## Regge
Nessuna adozione con riga di un altro claim forse sulla riga; box Estimated → `Unverified` tenuto; mn2 invariato per acquisti e rettifiche; subtotale scambiato per totale è un errore di ruolo non aggravato dalla regola; tender e resto con etichette citate corretti.

## Minor
- m1 l'etichetta adottata non entra nella semantica dei pagamenti (`LabelOf(refs)` con i soli riferimenti citati: riconoscimento del resto, tender etichettato come buono/carta, metodo dall'etichetta). Intercettato da `PaymentMismatch`, ma da correggere.
- m2 la descrizione di un articolo può essere adottata come etichetta di un pagamento o del totale citato sul box del suo importo: l'articolo sparisce senza anomalia (prima: `Conflict` con anomalia). Il ledger manda in revisione ma la riga persa non è indicata. Correzione proposta: adozione solo se l'importo è stampato dopo l'ultima riga d'acquisto accettata.

## Nit
Testi citati da Info o Note esclusi anche dal conteggio "un solo testo sulla riga".
