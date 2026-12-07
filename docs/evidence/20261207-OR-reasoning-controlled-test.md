# Prova controllata — ReceiptExtractor su Qwen3.8 Flash con reasoning disattivato

Data: 2026-12-07. Ambiente: demo bStation (stack Portainer `bbasket_dev`, `dev` `87cad9f`). Segue il [report di regressione](20261207-OR-extractor-regression.md). Nessun dato reale in questo documento.

## 1. Esito

**PASS.** Con `reasoning: {enabled: false}` e budget di generazione 4096, `qwen/qwen3.8-flash` legge correttamente lo scontrino sintetico. Risultati:

- 9 articoli su 9, importi esatti.
- Totale stampato e calcolato coincidono (24,49 €), compreso lo sconto.
- Intestazione completa.
- 0 token di ragionamento, `finish=stop`, schema `Validated`, 9,6 s, 0,00093 USD.

La causa del fallimento della revisione 6 (RC1, tutto il budget consumato dal ragionamento nascosto) è confermata e corretta dall'integrazione, non dal cambio di modello.

## 2. Privacy (P6)

`qwen/qwen3.8-flash` non ha endpoint ZDR: la lista `/endpoints/zdr` non lo contiene ed è servito solo da Alibaba. Con la policy protetta (`data_collection: deny`, `zdr: true`) la chiamata fallisce correttamente con `NoCompliantEndpoint`.

La demo è in policy **permissiva** per scelta dell'amministratore, impostata dal pannello prima di questa attività. Per questo la prova usa **solo un'immagine sintetica**: negozio, partita IVA e articoli fittizi, generata localmente e non presente nel repository. Lo scontrino reale della revisione 6 non è stato reinviato.

## 3. Configurazioni AI

| Revisione | ReceiptExtractor | Reasoning | Budget | Altri specialisti |
|---|---|---|---|---|
| 5 (baseline) | Sparky Qwen3.5-35B-A3B | deploy (thinking off) | 4096 (contratto) | Sparky |
| 6 (fallita) | OpenRouter qwen3.8-flash | non specificato → attivo di default | 4096 | Sparky |
| 7 (prova) | OpenRouter qwen3.8-flash | **Off** esplicito | **4096** esplicito | Sparky, invariati |
| 8 (confronto) | Sparky Qwen3.5-35B-A3B | deploy | contratto | Sparky |
| 9 (attiva) | uguale alla 7 | Off | 4096 | Sparky |

La revisione 6 non è stata modificata. La 7 è stata creata dal pannello Admin AI. La 9 ripristina la configurazione scelta dall'amministratore dopo il confronto.

## 4. Chiamata diretta (prima dell'implementazione)

Stesso prompt, schema e testo sintetico dell'app, una chiamata per variante.

| Variante | finish | Token input | Token output | Token reasoning | Contenuto | Costo USD |
|---|---|---|---|---|---|---|
| Nessun parametro `reasoning` (come rev. 6) | `length` | 1885 | 4096 | 4096 | vuoto | 0,00221 |
| `reasoning: {enabled: false}` | `stop` | 1849 | 1337 | 0 | 3580 caratteri, JSON valido | 0,00091 |

La riga senza parametro riproduce esattamente il fallimento reale della revisione 6.

## 5. Prova end-to-end nella demo (revisione 7)

Upload dell'immagine sintetica dalla PWA («Carica ed estrai»). Job `Succeeded` in circa 69 s.

| Specialista | Provider | Chiamate | Esito | Latenza |
|---|---|---|---|---|
| ReceiptTranscriber | Sparky LFM2.5-VL-3B | 2 (tile) | Succeeded/Validated | 6,1 s + 5,9 s |
| ReceiptExtractor | OpenRouter qwen3.8-flash (Alibaba) | 1 | Succeeded/Validated | 9,6 s |
| ProductResolver | Sparky Qwen3.5-35B | 1 | Succeeded/Validated | 21,2 s |
| MerchandiseClassifier | Sparky Qwen3.5-35B | 1 | Succeeded/Validated | 24,5 s |

Ledger dell'estrattore, con i nuovi campi P4:

- **Generazione:** `reasoning_requested=off`, `max_output_tokens_requested=4096`.
- **Token:** input 1931, output 1368, reasoning 0, utili 1368 (`visible_output_measured=false`, cioè derivato).
- **Esito:** `finish=stop`, `validation=Validated`, costo `Reported` 0,000933 USD.
- **Provenienza:** `data_policy=permissive`, contratto `receipt-interpret-v5`.

Diagnostica attiva (privata, ritenzione 72 h).

## 6. Confronto sullo stesso input

Rielaborazione dello stesso scontrino con la revisione 8 (estrattore Sparky) dal pannello «Rielabora immagini», con anteprima della configurazione (P5). Job in circa 81 s.

| | Qwen3.8 Flash, reasoning off (rev. 7) | Sparky Qwen3.5-35B (rev. 8) |
|---|---|---|
| Articoli | 9/9, una riga per articolo | 11 righe: le righe di dettaglio di yogurt (2 × 0,89) e mele (1,234 kg × 2,49 €/kg) diventano articoli separati |
| Importi riga | 9/9, quantità e prezzo unitario dove stampati | 2 articoli senza importo (`UnreadAmount`) |
| Totale stampato/calcolato | 24,49 / 24,49 | 24,49 / 24,49 |
| Intestazione (negozio, P.IVA, data, ora, documento) | completa | completa |
| Anomalie | 1 (pagamento: `TokenAlreadyUsed`) | 3 (2 `UnreadAmount` + pagamento) |
| Latenza estrattore | 9,6 s | 23,1 s |
| Costo estrattore | 0,00093 USD | locale |
| Esito bozza | `Incomplete` (da verificare) | `Incomplete` (da verificare) |

Entrambe le bozze sono `Incomplete` per un comportamento dell'assemblatore indipendente dal modello: il pagamento elettronico di 24,49 viene scartato perché il suo importo coincide col totale già usato (`TokenAlreadyUsed`). Restano anche gli avvisi di copertura e tile (ADR-36). Un solo campione per configurazione: indicativo, non una misura statistica.

Rispetto al fallimento della revisione 6 (0 righe, `finish=length`, 4096 token di ragionamento), la differenza è interamente spiegata dal parametro `reasoning`.

## 7. Verifiche UI (browser Chromium, demo reale)

1366 px e 375 px, tema chiaro e scuro, nessuna eccedenza orizzontale:

- Admin AI: sezione «Reasoning e budget», badge policy dati, capacità del modello.
- Consumi: colonne «Budget richiesto», «Reasoning richiesto» e «Token utili».
- Dettaglio scontrino: banner «Lettura incompleta».
- Pannello di rielaborazione con anteprima.

Una revisione precedente senza impostazione esplicita (rev. 6) chiede di scegliere il reasoning prima del salvataggio.

## 8. Limiti e rilievi

- La verifica del contratto a pagamento («Verifica contratto») non è stata eseguita: la prova end-to-end la sostituisce.
- L'anteprima di rielaborazione mostra «Ragionamento: non specificato (revisione precedente)» anche per Sparky. Il testo corretto sarebbe «Impostazione del deploy»: difetto di sola etichetta.
- Il pagamento scartato con `TokenAlreadyUsed` quando coincide col totale è un comportamento dell'assemblatore da rivalutare, separato da questa attività.
- Restore del backup non provato.

## 9. Spesa sperimentale OpenRouter

0,00312 USD per le chiamate dirette, più 0,00093 USD per la prova nella demo: **circa 0,0040 USD** sul limite autorizzato di 0,05.

## 10. Addendum — pagamento conservato e etichetta Sparky

Nessuna nuova chiamata AI: replay offline delle risposte già acquisite (rev. 7 e rev. 8).

**Causa del pagamento scartato.** Nella trascrizione la riga «TOTALE COMPLESSIVO» non ha importo (letta come blocco titolo). Entrambi i modelli hanno indicato come totale il token 24,49 della riga «PAGAMENTO ELETTRONICO». Il totale, risolto per primo, consumava il token e il pagamento cadeva con `TokenAlreadyUsed`. Il «totale stampato» mostrato prima era quindi il pagamento che confermava se stesso.

**Correzione.** Il token di una riga di pagamento (etichetta con un metodo e senza «totale», citata da un pagamento) resta al pagamento. Il totale prende l'importo della propria riga etichettata quando c'è, con lo stesso valore; altrimenti viene segnalato come mancante. «TOTALE CARTA» e i casi ambigui restano invariati.

| Replay | Esito | Pagamenti | Totale stampato | Anomalie |
|---|---|---|---|---|
| Qwen3.8 Flash prima | Incomplete | 0 | 24,49 (dalla riga del pagamento) | pagamento scartato |
| Qwen3.8 Flash dopo | Incomplete | 1 (carta 24,49) | mancante | totale non letto |
| Qwen3.8 Flash dopo, se il totale fosse trascritto | **Completed** | 1 | 24,49 (riga del totale) | nessuna |
| Sparky dopo | Incomplete | 1 | mancante | totale non letto, 2 importi riga |

Lo stato residuo `Incomplete` dipende dal totale non trascritto, non dal pagamento: è legittimo ed è registrato come EV-TOT1. Sullo scontrino reale controllato dall'utente totale e pagamento erano già letti correttamente. Test: 5 nuovi casi; suite 1228/1228; mirati su dev 104/104.

**Etichetta.** L'anteprima di rielaborazione mostra «impostazione del deploy (Sparky)» per i provider locali, verificato nella demo dopo il redeploy.
