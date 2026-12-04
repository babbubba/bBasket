# X4 — review finale backend (R7 architettura/test, R8 sicurezza) con decisioni del coordinatore

Oggetto: B1-fix `a27e4ec`/`28b427e`, B2-fix `a651f70`/`e1a31ef`. Reviewer opus/high, sola lettura. R7: nessun critical/high. Le migrazioni `X4Retailers` e `X4PrintedMerchantKey` non sono rilasciate e possono essere modificate.

## R7 — decisioni (vincolanti per B3-fix)
| ID | Sev | Difetto | Decisione |
|---|---|---|---|
| R7-M1 | medium | Collisione chiave nome chain dal backfill mai chiudibile: riaperta a ogni `--migrate`; dopo Deprecate l'item resta irrisolvibile (409 `record_state_changed`) | Esito persistente: il backfill salta chain non Verified e chain con item `BackfillKeyCollision` già risolto; la risoluzione della collisione accetta anche record Deprecated. Test: collisione → risoluzione (entrambe) → backfill di nuovo → nessun nuovo item, nessun item irrisolvibile |
| R7-M2 | medium | Drill-down spesa per `storeId`/`chainId` include scontrini che il riepilogo conta nei gruppi stampati | Con `storeId`/`chainId` filtrare `VerifiedStore`, coerente con il riepilogo. Test: store deprecato nella stessa chain in A05 |
| R7-M3 | medium (test) | Nessun test che la sospensione di store/chain ritiri i prezzi osservati | Test in workspace `NewOwnerAsync`: revoca → fonte `IdentitySuspended` e osservazione inattiva; reinstate solo store → ancora pending; reinstate chain → osservazione torna una volta; invarianti globali |
| R7-L1 | low | Chain sospesa: i suoi store ancora Verified restano cercabili e collegabili | Un'unica query condivisa «store verificati» (store verificato e chain Verified) usata da PATCH bozza, preview/relink, ricerca store, spesa, diagnostica e proiezione dove applicabile |
| R7-L2 | low | Trigger: qualunque versione non nulla diversa è accettata | Richiedere versione crescente (`OLD.version IS NULL OR NEW.version > OLD.version`) nella migrazione non rilasciata; test downgrade rifiutato |
| R7-L3 | low | Test di upgrade parte da `X4Retailers`, non dalla release beta.1 | Aggiungere percorso combinato: schema `OrProviderSettings` con store e revisioni pubblicate → entrambe le migrazioni → entrambi i backfill (due volte) |
| R7-L4 | low | Fallback morto `?? prior.FiscalFingerprint` in `NonEconomicRevision.cs:33` | Rimuovere: risultato nullo azzera il fingerprint |
| R7-L5 | low | Duplicazioni («store verificato» ×3, `StoreRelink.Fingerprint`) | Coperto da L1; rimuovere il duplicato fingerprint; predicato SQL promozione: test di coerenza con `DiscountFacts` |
| R7-L6 | low | Wording decisioni | Accettato: prefisso ignoto → 422 `invalid_printed_group` (convenzione R3-L5); località = CAP, altrimenti sigla provincia |
| R7-L7 | low | Test di revoca su `Fixture.AccountA` condiviso | Migrare a `NewOwnerAsync` |
| R7-risk | — | Scansione a blocchi di 200 per `promo`/`basis` senza budget | Superata da R8-L5 (budget di scansione) |

## R8 — sicurezza: decisioni (vincolanti per B3-fix)
Esito: nessun critical/high/medium; isolamento workspace, autorizzazioni, limiti input, SQL parametrizzato, logging e ordine di deploy verificati OK.

| ID | Sev | Difetto | Decisione |
|---|---|---|---|
| R8-L1 | low | La chiave `pmk1:` è testo in chiaro (nome, via, civico, CAP di scontrini privati) e viaggia in query string GET → log di errore nginx, backup dei log | La chiave `pmk1` resta solo lato server. Il client vede un handle opaco = base64url(SHA-256(workspaceId \| chiave)) troncato a 128 bit, persistito e indicizzato `(workspace_id, handle)` accanto alla chiave (migrazione non rilasciata, stesso trigger). `printedKey`/`printedGroup` trasportano solo l'handle. Ricerca store `q` (può contenere un indirizzo stampato): diventa POST con body, come alias e prefill |
| R8-L2 | low | Nuovi collegamenti a store con chain non Verified | = R7-L1 (query condivisa store+chain verificati) |
| R8-L3 | low | Approvazione proposta store non verifica il paese della legal entity | Stessa regola dei percorsi curatore: 422 `legal_entity_country_mismatch` in approvazione; `Describe` mostra la legal entity; test |
| R8-L4 | low | Ricerca store non usa l'indice trigram (COALESCE/OR) e accetta parole di 1 carattere | Colonna di ricerca unica normalizzata (nome, indirizzo, città, CAP, codice) con indice trigram GIN e filtro diretto; parole < 2 caratteri ignorate; commento corretto. Nessun rate limit (lettura, input già limitati) |
| R8-L5 | low | `/prices/personal` con `promo`/`basis` può scansionare l'intero workspace | Budget di scansione per richiesta (2.000 righe) con `nextCursor` alla posizione raggiunta anche a pagina corta; test. Sostituisce l'accettazione di R7-risk |
| R8-I1 | info | Trigger: versione chiave può oscillare | = R7-L2 |
| R8-I2 | info | Regola store/chain aggirabile cambiando il nome stampato con store già impostato | Eseguire il controllo mismatch anche quando cambia il nome esercente con store impostato; test |
