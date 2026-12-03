# X4 — review finale frontend (R9) con decisioni del coordinatore

Oggetto: `680f97a..1c07237` (follow-up F1/F2). Reviewer opus/high, sola lettura; lint, typecheck e build exit 0. Nessun critical/high. Decisione: correggere tutto nel pacchetto F3-fix, che recepisce anche i contratti di B3-fix (ricerca punti vendita in POST, handle opaco del gruppo stampato).

| ID | Sev | Difetto | Decisione |
|---|---|---|---|
| M1 | medium | Messaggi d'errore server da due fonti: `receipt-client.ts` `explain()` duplica e diverge da `shared/problems.ts` (409/412/429 generici nel dettaglio scontrino) | Un unico catalogo codici/stati in `shared/`; `explain()` diventa wrapper sottile con override contestuali espliciti (relink `store_chain_mismatch`, 403 proposta) |
| M2 | medium | Filtro insegna/punto vendita dei prezzi limitato a 100 chain e 100 store; id applicato oltre il limite invisibile | Punti vendita dalla ricerca server (contratto B3-fix) con cursore; chain con paginazione; filtro applicato non presente nella lista mostrato come chip con etichetta da `getStore`/`getRetailChain` e «Rimuovi» |
| L1 | low | `store-picker.ts` `openChain()` lascia `storeBusy` acceso | Rilasciare il flag a ogni cancel/errore |
| L2 | low | Select punti vendita della spesa include righe di gruppi stampati | Solo righe `identity === 'Verified'` |
| L3 | low | Deep link perso dopo errore parziale di caricamento | Segnare gestito solo quando un ramo ha aperto il pannello |
| L4 | low | «Mostra» può non fare nulla (default scritti nell'URL, confronto su query) | Decidere il reload sulla query interpretata e non scrivere parametri uguali al default |
| L5 | low | «Escludi promozioni» mantiene i punti con promozione non nota | Dichiararlo nell'etichetta («le promozioni non note restano incluse») |
| L6 | low | «Riprova» dopo `invalid_printed_group` reinvia la chiave scaduta | Output `staleGroup`: il padre ricarica il riepilogo e chiude il gruppo |
| L7 | low | Errore di validazione periodo mostrato come errore server con «Riprova» | Messaggio di validazione legato ai campi data, senza stato d'errore |
| L8 | low | `$any` reintrodotti nei template F1 | Template ref, nessun `$any` |
| L9 | low | `aria-label` del drill-down spesa non contiene il testo visibile; manca `aria-controls` | Label che include il testo visibile + `aria-controls` |
| L10 | low | Scontrino in mismatch segnalato solo dal colore | Marcatore testuale «Altra insegna» |
| L11 | low | `touched` non azzerato al cambio scontrino nella proposta | Reset nel ramo nuovo scontrino |
| L12 | low | `shared/` dipende da `receipts/` | Spostare `RequestFailed`/estensioni problem (e il client HTTP condiviso) in `shared/` |
| L13 | low | Formattazione store/date duplicata; costante `punto-vendita` ripetuta | Un formatter store, `day()` ovunque, import di `storeSection` |
| L14 | low | «negozio stampato» nei messaggi; glifo nell'`aria-label` del back | «punto vendita stampato»; niente glifi nelle label. Chiave URL `negozio` invariata |
| L15 | info | Testo libero `q` nell'URL dei prezzi personali | Togliere `q` dall'URL (può contenere testo stampato); restano solo id ed enum. `nome` (etichetta catalogo globale) ammesso |
| L16 | low | Il client interpreta il testo libero `comparison.reason` del mercato | Enum del motivo nel contratto (aggiunto a B3-fix); client con mappa esaustiva |

Verificato OK: scarto risposte obsolete e rilascio dei busy (salvo L1), nessun loop effect/navigazione, chiavi opache mai costruite o interpretate, nessun prezzo unitario lato client, personale e mercato separati, mappe enum esaustive, nessun `innerHTML`/console, CSRF, Idempotency-Key ed ETag/412 corretti, nessun redirect da query, grafico accessibile, `role="alert"` sugli errori, layout fluido senza colori o larghezze fisse.
