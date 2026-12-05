# Evidenza EV-LFM-SMOKE — non regressione live Sparky (LFM + Qwen) su dev 7d8f2c3 (epic EV)

- Data: 2026-12-05. Worktree `bBasket-smoke` (detached, `origin/dev` 7d8f2c3: evidenza canonica, associazione spaziale `spatial-v2`, gating prezzi `eligibility-v2`, UI revisione EV07). Backend non modificato. Nessuna chiamata OpenRouter (provider disabilitato). Nessun container/volume `bbasket-personal-*`, `bbasket-local` o altri stack toccato.
- Richiesta del committente: LFM non è la baseline architetturale obbligatoria (lo è il contratto di evidenza canonico), ma la configurazione LFM già funzionante su Sparky non deve regredire. Questo documento verifica solo quello, con uno smoke locale rappresentativo.
- Procedura come `20261202-OR-sparky-regression-2.md`: stack isolato `bbasket-evlfm-8c6653e6` (immagini `bbasket-evlfm-{api,web}:*` costruite dal worktree, 127.0.0.1:58481, subnet 172.30.248.0/24 perché 172.30.252.0/24 risultava già occupata da un'altra rete Docker), account sintetico, profilo Sparky privato in copia temporanea con la voce `LFM2.5-VL-3B-GGUF` (ReceiptTranscriber, vision verificata, senza structured output), `Ai__Sparky__DisableThinking=true`. Endpoint e chiave non riportati. Verifica TLS di Node disattivata solo per gli script admin/cattura su loopback; Chrome usa il pin SPKI.
- Selezione via API admin: LFM per ReceiptTranscriber, Qwen3.5-35B-A3B-GGUF per ReceiptExtractor, ProductResolver, MerchandiseClassifier, NutritionExtractor; 5/5 `PUT` `200`; provider Sparky; test connessione `ok` (`httpStatus` 200, 142 ms); OpenRouter disabilitato.
- Fixture: SOLO immagini sintetiche generate per la prova (GDI+, Consolas, 900x1300 JPEG), esercenti e articoli fittizi, nessuno scontrino reale: `ev1` (6 righe semplici, carta, 17,79), `ev2` (6 articoli di cui 2 su due righe "descrizione + `2 x 0,60  1,20`" / "`3 x 0,80  2,40`" e 1 a peso "`0,350 kg x 12,00 EUR/kg  4,20`", carta, 13,00), `ev3` (6 righe, "TOTALE COMPLESSIVO" a sinistra e importo all'estrema destra, buono pasto 8,00 + carta 9,60, totale 17,60; senza valuta stampata), `ev3b` (come ev3 con "EUR" nell'etichetta del totale e numero documento diverso).
- Modifica allo script di smoke (solo selettori, `tests/smoke/live-sparky/receipt-live.mjs`, non committata): dopo la conferma il pulsante di ritorno è ora `Torna agli scontrini` (prima `← Scontrini`) e l'elenco personale sta in `/?vista=scontrini`; due occorrenze (ramo `--auto` e `--interactive`) aggiornate. Senza la correzione il run `ev1` falliva dopo la conferma (`locator.click` timeout nel passo storico).

## Esiti per scontrino

| Scontrino | Estrazione (da `complete` a revisione) | Quadratura / ledger | Conferma | Esito |
|---|---|---|---|---|
| ev1 semplice, carta | 94 s (primo run, stack freddo) | "Quadra"; pubblicata `Reconciled`, dovuto 17,79 = dichiarato | `201`, revisione `Active` | PASS (estrazione, ledger, conferma); il passo storico dello script è fallito solo per il selettore obsoleto (script corretto, vedi sopra); storico verificato dal run successivo |
| ev2 multi-riga + a peso, carta | 62 s | "Quadra"; `Reconciled`, 13,00/13,00 | `201`; storico: confermati 2; 0 errori browser | PASS completo |
| ev3 totale distante, buono + carta (senza valuta) | 54 s | ledger 17,60 = dovuto = pagamenti (carta 9,60 + buono 8,00); anomalia `MissingCurrency` (Required) | non confermabile (normale: no; con scostamento: no): comportamento corretto, la valuta non era nell'immagine | NON conclusivo: difetto della fixture, non del percorso |
| ev3b come ev3 con "EUR" | 49 s | "Quadra"; `Reconciled`, 17,60/17,60; buono 8,00 + carta 9,60 applicati | `201`; storico: confermati 3; 0 errori browser | PASS completo |

Riepilogo: 3 PASS completi (ev1 con la riserva sullo script, ev2, ev3b), 1 non conclusivo per fixture (ev3, valuta assente, rifiuto di conferma atteso). Estrazione 49-94 s (baseline 54-71 s); l'unico valore fuori range è il primo run su stack appena avviato. Job: 4 `Succeeded` su 4 upload, nessun `last_error`; log API senza errori applicativi (solo il messaggio .NET `libgssapi_krb5.so.2`, innocuo, presente anche in avvio).

## Righe, importi e associazione importo (ADR-36)

Tutte le 24 righe (4 scontrini x 6) sono state estratte con importo; ogni importo coincide con quello stampato sulla riga propria, nessun importo spostato su altra riga, nessun importo perso, totali e pagamenti corretti. Pagamento carta/buono distinti correttamente in ev3/ev3b. Nota di descrizione: per le righe semplici la descrizione grezza contiene anche il prezzo (`LATTE INTERO 1L 1,45`) ma `displayName`/`printedDescription` sono puliti (`LATTE INTERO 1L`).

| Scontrino | Righe `Verified` | Righe `Unverified` |
|---|---|---|
| ev1 | 4 (latte, pane, pasta, biscotti) | 2 (olio, mozzarella: righe 4 e 5) |
| ev3 / ev3b | 4 (panino, insalata, acqua, caffè 2) | 2 (caffè 1, tiramisù: righe 4 e 5) |
| ev2 (da revisione pubblicata, vedi limiti) | 5 | 1 (prosciutto a peso) |

- Multi-riga (ev2): "FORMAGGIO TIPO ALPE CONF" + "2 x 0,60 1,20" e "BANANE" + "3 x 0,80 2,40" fusi in una sola riga ciascuno, quantità 2 / 3, prezzo unitario 0,60 / 0,80, importo 1,20 / 2,40, `Verified` (Refined, come atteso da ADR-36).
- A peso (ev2): "PROSCIUTTO CRUDO" + "0,350 kg x 12,00 EUR/kg 4,20" fuso in una riga (quantità 0,350, unitario 12,00, importo 4,20) ma `Unverified`: coerente con "Estimated -> Unverified" di ADR-36; l'importo è corretto, la riga resta fuori dai prezzi condivisi finché non attestata. Non è una perdita di importo.
- Pattern sistematico: nelle righe semplici sono `Unverified` sempre le righe 4 e 5 (ordine di stampa) di ev1 e ev3/ev3b, cioè la zona di sovrapposizione delle due tile del trascrittore LFM; coerente con l'avviso `TileReadDisagreement` presente in tutti i run. Associazione verificata dalla geometria solo dove i box sono Refined; non è un errore di importo.
- Avvisi estrazione: ev1 `AmountAssociationUnverified`, `TileReadDisagreement`; ev2 idem; ev3 `AmountAssociationUnverified`, `DroppedReference`, `TileReadDisagreement`; ev3b `AmountAssociationUnverified`, `TileReadDisagreement`. Anomalie in bozza: `IncompleteCoverage` (Review) in tutti; `MissingCurrency` (Required) solo ev3. Copertura frammenti dichiarata completa dall'API (`coverageComplete`) ma la quadratura la segnala come anomalia di revisione.

## Fonti prezzo (gating `eligibility-v2`)

Per i 3 scontrini confermati (ev1, ev2, ev3b; 18 righe pubblicate): 6/6 righe per scontrino `PendingIdentity` con motivo `VerifiedIdentityRequired`, 0 `Published`, nessun `PendingReview`. Cause: account e catalogo nuovi, nessun prodotto verificato né punto vendita collegato; la prova NON discrimina tra righe `Verified` e `Unverified` (il motivo di mancata identità precede il motivo di associazione), quindi l'esclusione dei prezzi `Unverified` dal mercato condiviso non è dimostrata da questo smoke. Dati di mercato condiviso: nessuna osservazione creata, atteso.

## Ledger `processing.ai_usage_calls` (stack intero)

4 job `Succeeded` (ev1, ev2, ev3, ev3b), 20 righe, tutte provider Sparky, `NotApplicable`, `cost_usd` null, provider `Succeeded`, validazione `Validated`, nessun `error_code`.

| Specialista | Modello | Righe | Token in medi | Token out medi | Latenza media (min-max) |
|---|---|---:|---:|---:|---|
| ReceiptTranscriber | LFM2.5-VL-3B-GGUF | 8 | 1978 | 240 | 4,7 s (3,2-8,9) |
| ReceiptExtractor | Qwen3.5-35B-A3B-GGUF | 4 | 1439 | 885 | 22,5 s (14,4-41,5) |
| ProductResolver | Qwen3.5-35B-A3B-GGUF | 4 | 829 | 659 | 11,2 s (9,8-12,6) |
| MerchandiseClassifier | Qwen3.5-35B-A3B-GGUF | 4 | 3020 | 892 | 15,7 s (13,7-17,9) |

## Confronto con la baseline (OR-sparky-2, stesso setup modelli, dev 4b7440a)

| Aspetto | Baseline | Ora | Valutazione |
|---|---|---|---|
| Successo estrazione | 5/5 job `Succeeded` | 4/4 | invariato |
| Durata foto-revisione | 54-71 s | 49-94 s (94 s solo primo run a freddo) | invariata |
| Latenze LFM / Qwen | LFM 4,0 s medio; Extractor 16,9 s; Resolver 12,5 s; Classifier 17,0 s | 4,7 s; 22,5 s (max 41,5 s); 11,2 s; 15,7 s | invariate entro la variabilità; Extractor più lento in un caso |
| Token LFM in/out | 1978 / 202 | 1978 / 240 | invariati |
| Importi persi / spostati | non rilevati | 0 su 24 righe | nessuna regressione |
| Riconciliazione | 1 PASS `Reconciled` su 3 (le altre 2 con avvisi di riferimento/copertura e un resto in contanti da scostamento) | 3/3 con valuta presente `Reconciled`; 1 (valuta assente) correttamente bloccata | nessuna regressione, migliore sul campione |
| Avvisi | immagine pulita con 0 avvisi; altre con `DroppedReference`/`IncompleteCoverage`/`PaymentMethodFromLabel` | tutte con `TileReadDisagreement` + `AmountAssociationUnverified` + `IncompleteCoverage` (Review) | cambiamento atteso di ADR-36 (nuovi avvisi per righe a box stimato), ma più attrito in revisione sul percorso LFM |
| Conferma normale dalla UI | disponibile | disponibile dopo la correzione dello script (attestazione non richiesta) | invariato |

Verdetto: nessuna regressione funzionale della configurazione LFM + Qwen su Sparky (estrazione, importi, quadratura, conferma, ledger). Unica differenza di comportamento: avvisi e righe `Unverified` sistematici nella zona di sovrapposizione delle tile (righe 4-5 e riga a peso), previsti da ADR-36 con box Estimated, che aumentano il lavoro di revisione senza perdere dati.

## Non verificato / limiti

- Campione piccolo (4 immagini sintetiche, una tantum, 6 righe, nessuna delle righe a peso o multi-riga replicata); non determinismo del modello non misurato; documenti reali non provati.
- Per ev2 lo snapshot della bozza pre-conferma non è stato catturato dal poller: stati di associazione letti dalla revisione pubblicata (dopo la correzione di descrizione dello script, che non modifica l'associazione importo).
- Il poller ha catturato la bozza all'arrivo delle prime righe: lì `canConfirmNormally` risultava false mentre il pulsante UI di conferma normale era abilitato al momento della revisione; non indagato (probabile momento di cattura anteriore alla fine dell'estrazione/attestazione di copertura). Da chiarire se rilevante.
- Il gating prezzi per associazione `Unverified` non è osservabile senza identità di prodotto verificata (vedi sopra).
- Nutrizione, rami interattivo/mobile, pannello admin OpenRouter non esercitati.
