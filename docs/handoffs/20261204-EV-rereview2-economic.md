# EV — terza review di integrità economica (read-only) su `a60306e..7357c4f`

Verdetto: **APPROVE** (persistito dal coordinatore; il revisore era read-only).
Test: suite non-DB su 7357c4f → exit 0, 835 superati, 153 ignorati; 16 sonde del round 1 rieseguite più 15 nuove, in una copia esterna al repository. Suite completa con DB eseguita dal coordinatore su 7357c4f: exit 0, 987 superati, 0 falliti, 1 ignorato.

## Stato
CLOSED: MJ1 (regola dell'ancora), MJ2 (riga aggiunta da `Widen` con testo proprio → `Unverified`), mn2 (occupazione della riga anche con suffisso IVA), mn3 (nota sulla riga di un importo impilato → `EconomicRowAsNote`), mn4 (sottoinsiemi di importi Info), mn5 (fusione a gruppi per multiinsieme di parole + regola della lettura più completa), mn6 (testo senza box separato dall'importo da righe posizionate). Accettati: mn1 (ADR-36), mn7 (intercettato da `PaymentMismatch`).

## Nuovi finding (minor, solo verso la revisione, mai verso il mercato)
- n1 falso positivo della regola dell'ancora: etichetta citata sopra la descrizione e box IVA non citato sulla riga dell'importo → `Unverified` con anomalia su una ricevuta pulita. Correzione generica proposta: riga dell'importo propria se il frammento del claim è il testo più a sinistra della riga visiva.
- n2 residuo di MJ2 nella famiglia di mn1: riga dell'articolo successivo con quantità × prezzo unitario = importo fatta passare per riga di dettaglio da un claim che cita solo la descrizione superiore senza prezzo. Documentato in ADR-36 come rischio accettato.
- n3 falsi positivi della ricerca per sottoinsiemi (righe di riepilogo sconti/risparmio prima del totale; oltre 12 importi informativi tutti segnalati): informativi, non bloccano la conferma.

## Accettazione offline (scontrino reale, solo ambiente locale)
AFTER-3 (7357c4f) identico ad AFTER-2 (a60306e), output assemblato byte per byte: 9/9 righe articolo `Verified` sulla propria riga stampata per LFM nativo, qwen3-vl-30b e qwen3.6-35b; nessun importo di altra riga né duplicato; totale e pagamento verificati. Resta `UncoveredAmount` sul voucher perché l'oracolo non lo cita: verificabile solo con un replay live autorizzato.
