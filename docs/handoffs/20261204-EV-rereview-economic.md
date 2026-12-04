# EV — seconda review di integrità economica (read-only) su `9db7e55..a60306e`

Verdetto: **APPROVE WITH CHANGES** (persistito dal coordinatore; il revisore era read-only).
Test: suite non-DB su a60306e → exit 0, 818 superati, 153 ignorati. Sonde avversariali in una copia esterna al repository (`ZzReviewProbes` 13, `ZzReviewTileProbes` 3).

## Major
- **MJ1** Verified "sulla propria riga" tramite un box secondario con descrizione di un altro articolo, non citata, sulla riga dell'importo (`ReceiptSpatialRules.cs:126-127`, `ReceiptReferenceAssembler.cs:640-643`). Correzione: la scorciatoia `OnOwnRow` vale solo se l'ancora del claim è sulla riga dell'importo; altrimenti ramo stacked.
- **MJ2** `Widen` aggiunge una riga adiacente con descrizione propria mai citata e l'impilamento la verifica (`:767-780`, `ReceiptSpatialRules.cs:133-139`). Correzione strutturale: riga aggiunta da `Widen`, fuori dalla riga visiva delle righe citate, con testo proprio, che fornisce solo l'importo → al massimo Unverified.

## Minor
- mn1 residuo EVR1 (claim che cita due righe articolo complete, importo sulla seconda) confermato; mercato protetto da `Reconciled` e identità verificata; documentare come rischio accettato o chiudere con la regola di MJ2.
- mn2 regola "solo importo mai Verified" aggirata da un suffisso IVA (`1,20 B`, `HasOwnText`): applicare comunque il controllo di occupazione della riga.
- mn3 descrizione letta come Note sulla riga di un importo impilato: nessuna anomalia (D5 aggirato).
- mn4 M2 parziale: insiemi di più di due importi che si annullano non rilevati.
- mn5 falsi positivi nella fusione a gruppi (`ResolveGroups`): confronto per multiinsieme di parole più regola `Fuller`.
- mn6 una riga senza box ovunque nel segmento declassa tutti gli importi impilati: ignorare i testi senza posizione separati dall'importo da righe posizionate.
- mn7 `PaymentLabel.MethodOf` accettabile: i doppi tender sono intercettati da `PaymentMismatch` del ledger.

## Nit
spatial-v2 senza falsi Verified nelle sonde (righe strette con rumore 10 %, sovrapposizione 40 %); le anomalie aperte non bloccano la conferma ordinaria.

## Stato dei finding precedenti
CLOSED: B1a (residuo mn1), B1c, M1, m1, m3, m4, arch M1/M4/m1/m2/m5/m7. PARTIAL: B1b (mn2), B1d (MJ1, mn3), M2 (mn4), M3 (manca percorso unico fino a `PriceProjection`), m2. OPEN accettato: m5.
