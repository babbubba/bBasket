# G3 — smoke live M3 (2026-12-01)

Stack Compose isolato HTTPS (`bbasket-t18-live-*`, porta locale), Sparky privato: `LFM2.5-VL-3B-GGUF` per `ReceiptTranscriber`, `Qwen3.5-35B-A3B-GGUF` per gli altri specialisti, selezionati dal pannello admin. Account sintetici, un workspace per esecuzione. Foto reali R1 (bar) e R3 (supermercato) già usate in T18; nessuna foto, trascrizione o output modello nel repository. Solo codici e conteggi.

## Esiti finali (dev `bd899fc`)
| Verifica | Esito | Dettaglio |
|---|---|---|
| Selezione modelli per specialista (admin) | PASS | 5 selezioni salvate, contratti attivi `receipt-interpret-v4`, `product-resolve-v2`, `merchandise-classify-v2` |
| R1 foto→revisione→correzione→conferma→storico | PASS | 3/3 righe, 0 anomalie, Reconciled (dovuto = totale), risoluzione `Complete`: resolver 1 chiamata (3 righe), classificatore 1 chiamata (3 elementi, 0 rifiutati) |
| R3 foto→revisione→correzione→conferma→storico | PASS | 4/4 righe + sconto, 0 anomalie, Reconciled (dovuto = totale), warning `AmountFromCitedFragment`; resolver 1 (4 righe), classificatore 1 (4 elementi) |
| Duplicato stessa foto | PASS | rilevato e scartato con decisione |
| UI M3 a 375 px, tema chiaro e scuro (`/`, `/catalogo`, `/proposte`, `/impostazioni`, `/revisione-catalogo`, `/admin/ai`) | PASS 12/12 | shell renderizzata, nessun errore HTTP/console, nessun overflow orizzontale |
| Flusso A→B autenticato (alias verificato 400 g, zero chiamate testuali per noto classificato, 380 g in review, storico invariato, approvazione contestuale) | PASS (automatico) | [G3 acceptance](20261201-G3-acceptance.md): job, resolver e classificatore reali, output modelli fake |

Tempi foto→revisione osservati: 21–78 s (non SLA).

## Difetti trovati dal vivo e corretti
| Difetto | Causa | Correzione |
|---|---|---|
| Classificatore/resolver `InvalidSchema` | `reason` con `minLength 1`/`maxLength 256` faceva fallire il batch | contratti v2 con `reason` informativo fino a 1000 caratteri |
| Classificatore `InvalidSchema` su `categoryCandidateId` | il modello copia il candidato `C|id|percorso` | schema v2 senza pattern GUID; validazione per elemento con estrazione dell'ID dalla lista chiusa |
| Specialisti `InvalidInput` dopo un cambio di contratto | la revisione di configurazione fissava anche la versione del contratto | la revisione fissa il modello; la versione del contratto segue il codice distribuito (decisione registrata) |
| R3: 3 articoli scartati (`TokenOutsideCitedFragments`) | prompt v3 (aggiunta `Info`) induce Qwen a citare token di righe successive; replay v3 1/4, v2 4/4, v4 4/4 | prompt `receipt-interpret-v4`; assembler: allargamento a riga adiacente/stessa riga visiva non citata da altri; importo unico non usato stampato nelle righe citate per articoli/sconti, con warning |
| Link diretti alle nuove pagine → 404 nginx | allowlist route nginx ferma a `/` e `/accedi` | location per le route client + controllo nello smoke Compose CI |
| CI frontend rossa | advisory critico `cross-spawn` 7.0.x nella catena del generatore OpenAPI | override `cross-spawn` 7.1.2, audit 0 vulnerabilità |

## Limiti
- Un solo campione per foto dopo la correzione finale; variabilità del modello osservata (R3 v4 ha fallito una volta prima della regola sull'importo citato). Nessun benchmark.
- Righe riepilogative a fondo scontrino possono ancora produrre `UncoveredAmount` (falso positivo in revisione, nessuna perdita).
- Il flusso A→B con vision live non è stato eseguito: coperto dal test automatico con estrazione fake.
