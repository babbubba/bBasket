# X3 — evidenza: revisione, normalizzazione e catalogazione

Branch `feature/x3-review-catalog` (da `dev` `62b97ba`). Stack isolato usa e getta (`bbasket-t18-live-25097340`, porta 58465, subnet 172.30.249.0/24) costruito dal branch, Sparky reale con il profilo privato e modelli invariati: ReceiptTranscriber `LFM2.5-VL-3B-GGUF`, gli altri specialisti `Qwen3.5-35B-A3B-GGUF`. Account sintetici. Foto reale DPiù solo nella cartella privata; script Playwright (pinning SPKI) fuori dal repository. Stack, volumi, immagini e copia dei dati eliminati a fine prova. `bbasket-personal` è stato toccato solo in lettura: query read-only e un `pg_dump` per la copia.

## Cause verificate
Vedi [packet](../handoffs/20261201-X3-packet.md). Le proposte del collaudo personale **erano salvate**: 2 prodotti e 1 marca in bundle `Draft`, collegati a 2 righe con `proposal_id`; account con `CatalogCurator` e `AiConfigurationAdmin`. La riga non esponeva proposta e stato, e il form si chiudeva prima dell'esito.

## Test automatici
| Comando | Exit | Esito |
|---|---|---|
| `dotnet test tests/bBasket.Api.Tests` (PostgreSQL 18.7 effimero) | 0 | 468/468 |
| `dotnet test --filter ReceiptLineTextTests` | 0 | 31/31 (inclusi gli importi troncati `0,`/`,99` e le regole di validità aggiunte dallo smoke) |
| `npm run api:check`, `typecheck`, `lint` (coordinatore, dopo l'integrazione) | 0 | — |
| `npm run api:check`, `typecheck`, `lint`, `build` (subagente B) | 0 | — |

## Smoke live (PWA desktop 1280, Playwright)
| Criterio | Esito | Osservato |
|---|---|---|
| A normalizzazione | PASS | `BARRETTA PROTEIN 33_LOW 10,0% 1,49` → `BARRETTA PROTEIN 33_LOW`; nome AI «Barretta Protein 33 Low», variante «33 Low», famiglia «Barrette proteiche». Difetto trovato e corretto: importo troncato `0,` dopo l'IVA restava nella descrizione (`fae8434`). |
| B correzione economica | PASS | prezzo inserito sulle due Coca-Cola e modifica/ripristino dello Shopper: suggerimento AI valido, nome `Ai`. |
| C pulizia descrizione | PASS | test unitari + copia dei dati personali: descrizione ripulita a mano senza stale. Adottare il nome AI della riga non rende stale (`fae8434`). Aggiungere parole («Barretta proteica Protein 33 Low») cambia l'identità: stale, ricalcolo disponibile. |
| D cambio prodotto | PASS | «Tonno al naturale» al posto della riga tonno → stale; «Proponi manualmente al catalogo» resta disponibile. Zero→Light da test. |
| E anomalie | PASS | 2 `UnreadAmount` aperti → correzione di una Coca: 1 aperta, quella dell'altra riga → correzione dell'altra: 0 aperte, `LineAmountMissing` fuori da `activeWarnings`, storico intatto; persiste dopo refresh; sezione «Anomalie risolte» visibile. |
| F occorrenze ripetute | PASS | descrizione della prima barretta propagata alla seconda; importi 1,49/1,49 e 0,99/0,99 indipendenti. |
| G dettaglio riga | PASS | campo Descrizione = «Barretta Protein 33 Low» con badge «Suggerito dall'AI», testo stampato separato, bozza non modificata all'apertura. |
| H salvataggio proposta | PASS | «Crea proposta» → 201, collegata a entrambe le occorrenze (1 bundle), stato «Proposta salvata in bozza» e «Apri la proposta» dopo refresh, mai «Non riconosciuto». |
| I curatela | PASS | invio senza autorizzazione contributo → 403 spiegato in UI; dopo l'autorizzazione Catalog/Alias invio 200; approvazione curatore 200; riga «Prodotto collegato al catalogo», nome `Catalog`. |
| J riutilizzo | PASS | secondo scontrino: negozio `Matched`, le due Coca-Cola `VerifiedAlias` collegate senza ProductResolver (resolver su 6 righe, 1 chiamata). Prezzo diverso coperto da test automatico (stessa foto in live). |
| K contrasto | PASS | bianco su `#c2410c` 5,18:1 (chiaro e scuro), outline 17,49/15,61, disabilitati 6,99/6,00; nessun pulsante sotto 4,5:1. |

## Compatibilità con i dati della preview precedente
Copia (`pg_dump`) del DB personale caricata nello stack usa e getta, migrata con `X3ResolutionJobs` senza errori, letta da un account sintetico. Bozza estratta da `0.1.0-preview.3f72c36` (nel frattempo annullata dall'utente): righe Coca-Cola ripulite a mano **non stale**, due `UnreadAmount` **ResolvedManual** con abbinamento legacy, `LineAmountMissing` non attivo, stati proposta `Draft`/`Withdrawn` visibili, nessun errore pagina. I nomi AI restano quelli di v3 fino a un ricalcolo.

## Limiti
- `IncompleteCoverage` resta finché la copertura dell'estrazione non è attestata: la conferma normale richiede ancora l'attestazione anche con tutte le anomalie risolte (logica contabile non toccata).
- Il motivo «Insegna sconosciuta» del pannello resta quello calcolato all'estrazione finché non si ricalcola.
- Una nuova `from-line` con contenuto diverso crea una seconda proposta e ricollega la riga (comportamento voluto: contenuto diverso).
- Ricalcolo AI non provato live (test di integrazione A); hover/focus/active solo da valori CSS.
