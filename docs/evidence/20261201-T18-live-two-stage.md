# T18 — verticale live a due stadi

1 dicembre 2026, ramo `codex/t18-live`. Stack Compose isolato HTTPS, provisioning sintetico, Sparky privato (configurazione globale invariata). Foto reali, trascrizioni e output dei modelli restano fuori dal repository; qui solo aggregati.

## Pipeline adottata

Per ogni segmento dell'immagine, due chiamate:

1. **Trascrizione** — `ReceiptTranscriber` (LFM2.5-VL-3B, contratto `receipt-layout-v1`). Il modello risponde nel suo formato di annotazione layout nativo, letto in .NET da `ReceiptLayoutReader`. Le tabelle OTSL diventano una riga per riga stampata, e le descrizioni di immagini vengono scartate.
2. **Interpretazione** — `ReceiptExtractor` (Qwen3.5-35B-A3B, `receipt-interpret-v2`, JSON strict, senza immagine). Riceve i frammenti (`L1…`) e i token stampati candidati (`N1…`: date, ore, seriali, valuta, importi, aliquote) generati in .NET. Restituisce solo ruoli e ID, mai valori.
3. **Ricostruzione** — `ReceiptReferenceAssembler`, deterministico. I valori sono sempre letti dal token stampato e ogni riferimento è validato da solo: un riferimento errato scarta quel campo o evento, non lo scontrino. Quantità e prezzo unitario restano solo se riproducono l'importo stampato. Contanti applicati = consegnato − resto stampati. Poi mapper, ledger e revisione esistenti, invariati.

## Cause individuate e corrette

| Sintomo | Causa | Correzione |
|---|---|---|
| Riferimento respinto nel probe semantico | `VatTotal` puntava al token del totale: nessun totale IVA stampato, "EURO IVA" è un'intestazione di colonna. Il riuso era respinto correttamente, ma un fatto opzionale mai persistito faceva fallire tutto. | `VatTotal` rimosso dal contratto; validazione per campo. |
| Tutti gli eventi scartati nella prima prova live | Con ID con zero iniziali (`L011`) Qwen ha scritto `L11` nei riferimenti. | ID senza padding; `L011`→`L11` canonicalizzato, nessun altro ID accettato. |
| Header scartato nella pipeline vision precedente (`UnverifiedFiscalHeader`) | Una sola evidenza per campo; etichetta e valore stampati su frammenti diversi. | Superato: il fatto cita il token stampato e il suo frammento. |
| Duplicato della stessa foto non rilevato | L'impronta fiscale richiede numero e indirizzo, mai estratti. | Fatto `Address`; prompt sul numero del documento corrente. |
| Correzione PWA rifiutata (422) su articoli multi-frammento | La vista restituiva come descrizione il testo grezzo multi-riga, respinto al salvataggio. | Descrizione su una riga; `rawText` invariato. |
| Sconto perso dopo la correzione di una riga | La modifica righe cancellava tutte le componenti, anche le rettifiche stampate non legate a righe. | Rettifiche standalone conservate; invalidate solo quelle derivate dalle righe. |
| Sconti con meno finale (`1,00-`) non supportati | Regex importi del mapper. | Meno iniziale o finale. |

## Prove live PWA (Chrome, `receipt-live.mjs --auto`)

| Caso | Foto→revisione | Righe con importo | Revisione | Correzione → conferma | Pubblicato | Storico |
|---|---:|---:|---|---|---|---|
| WE COFFEE, desktop | 19–21 s | 3/3 | Quadra, 0 anomalie, copertura completa | PASS (attestazione dopo modifica) | Reconciled, dovuto = totale | PASS |
| WE COFFEE, mobile (360×780 touch) | 19 s | 3/3 | Quadra, 0 anomalie | PASS | Reconciled | PASS |
| WE COFFEE, stessa foto ricaricata | 19 s | 3/3 | Duplicato in sospeso, conferma bloccata | Decisione *DiscardDuplicate* con motivo, HTTP 200 | — | — |
| Supermercato R3 (sconto, pagamento elettronico) | 40 s | 4/4 | Quadra, 0 anomalie, copertura completa | PASS | Reconciled, dovuto = totale | PASS (UI e API) |
| Supermercato R2 (due pagamenti) — solo registrazione | 30 s | 9/9 | Da verificare: valuta assente, pagamenti non quadrati | Richiede correzione manuale dell'intestazione | non eseguito | — |

Tempi a confronto: la chiamata vision singola precedente arrivava in revisione in 63–87 s, con 3 righe e intestazione scartata. Durate del provider per WE COFFEE: trascrizione 8,9–12,9 s, interpretazione 9,4–12,6 s. Geometria su WE COFFEE: 25/25 frammenti con box; 13/22 righe annotate con testo e box (IoU ≥ 0,50) e 15/22 per sola geometria. Le righe delle tabelle hanno un box stimato per ripartizione della regione.

## Verifiche

- `dotnet test` (PostgreSQL 18.7 isolato, DB fresco): 83 passati, 0 falliti. Il test di configurazione AI richiede un DB fresco per esecuzione.
- `npm run lint`, `npm run typecheck`, `npm run api:check`: exit 0.
- `tests/smoke/Invoke-ComposeSmoke.ps1 -Port 58462` (provider fake, HTTPS): exit 0, stack rimosso.
- Retry transitorio con checkpoint e idempotenza: test .NET esistenti, aggiornati al budget di due chiamate per segmento.

## Limiti noti (non bloccanti)

- Copertura: LFM può omettere righe sui scontrini lunghi (R4/R5 nell'evidenza R2). Il ledger segnala la differenza e la revisione la risolve. Non è prevista una rilettura visiva automatica.
- Pagamenti multipli e valuta non stampata come `EUR`/`€` richiedono la correzione manuale (R2).
- Mobile verificato in emulazione Chrome, non su dispositivo fisico.
- Budget job invariato (8 chiamate): fino a 4 segmenti per job.
