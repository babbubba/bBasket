# Handoff 20261201 / X2-A2 / subagent (implementazione trascrizione: OTSL a celle, sotto-tile, budget)

- Timestamp UTC: 2026-12-01
- Parent session ID / task packet path: coordinatore X2, fase 2; regole in `%LOCALAPPDATA%\bBasket\private\pipeline-20261201\PHASE2.md` (fuori Git)
- Handoff file destination and transfer to coordinator (source + canonical path): `docs/handoffs/20261201-X2-A2-transcription.md` nel worktree `bBasket-x2a`; il coordinatore lo integra
- Active lock paths / claimed UTC: ownership `Extraction/ReceiptLayoutReader.cs`, `ReceiptExtractionTiles.cs`, `ReceiptExtractorStage.cs`, `ReceiptExtractionBudget.cs` e test relativi; rilasciata a fine lavoro
- Autore/role: subagente implementazione
- Requested / actual model ID and effort: Unknown / Unknown
- Escalation / delegation count: nessuna / 0
- Usage metrics: NOT AVAILABLE per l'agente; chiamate Sparky registrate sotto
- Branch/worktree, start HEAD, end HEAD: `feature/x2-a-transcription` (worktree `bBasket-x2a`), start `05b0758`, end = commit di questo lavoro
- Assigned task, R IDs, gate, owner: X2-A2, correzione trascrizione (disallineamento tabella, geometria), nessun gate
- Stato proposto: REVIEW
- Handoff precedenti consultati: `20261201-X2-A-transcription.md`
- Spec/ADR e versione consultate: AGENTS.md (baseline 3.4), PHASE2.md, BRIEF.md

## Scope e risultato
Obiettivo: (1) parser OTSL a celle; (2) trascrizione a sotto-tile dei segmenti alti con fusione deterministica; (3) budget coerente con le chiamate per tile; (4) test sintetici; (5) validazione live mirata. Non-scope: `AiTypes`, `AiContracts`, assembler, mapper, refiner (altri agenti).

Criteri:
1. Parser a celle: PASS (`ReceiptLayoutReaderTests`). `Cells` con "" per `<ecel>`/`<lcel>`/`<ucel>`/`<xcel>` (lo slot di colonna resta), `<srow>` riga dati con una cella, `Text` = celle non vuote unite da spazio, `Role=TableHeader` per righe con `<ched>` (oppure solo `<rhed>`), qualità `Detected` per regione a riga singola e `Estimated` per le quote di regioni multi-riga (anche per testo non tabellare), coordinate fino a 1005 clampate a 1000 (oltre: pagina incompleta come prima), nessuna riga persa (le annotazioni senza importi sono righe proprie).
2. Sotto-tile in `HarnessReceiptExtractor`: PASS. `ReceiptTranscription.ReadAsync` pianifica con `ReceiptTranscriptionOptions.Plan` (aspetto massimo 1,4, overlap 96 px, bande bilanciate, max 6), ritaglia (`CropBands`, decodifica una volta, JPEG q90), una chiamata `receipt-layout-v1` invariata per tile, `Parse`, `ReceiptBoxRefiner.Refine(tile)`, coordinate al segmento, fusione. Un tile che fallisce restituisce il suo fallimento (transitorio resta transitorio). Segmenti con aspetto <= 1,4 e immagini illeggibili: una sola chiamata sull'immagine originale (come prima; il refiner è applicato anche lì: è identità oggi).
3. Budget: PASS. Chiamate di un segmento = `CallsPerSegment + tile - 1`; `BudgetFor(IReadOnlyList<int> tile)` e `AffordableSegments(IReadOnlyList<int>, persisted)` (prefisso contiguo che entra; un segmento che non entra e i seguenti restano `BudgetExceeded`). Il budget fissato sul job usa i tile calcolati da larghezza derivata e altezza del segmento. Riserve di repair e risoluzione e `MaxCallsPerJob` invariati; `ProcessingJobStore` non toccato (non serviva).
4. Test sintetici: PASS (vedi tabella).
5. Live: PASS (14 chiamate Sparky, sotto il limite di 15).

Scelte da conoscere:
- Intestazione fusa: applicata solo alla PRIMA riga dati della tabella (non a una riga qualsiasi: un'annotazione con parole in una colonna numerica sarebbe stata scambiata per intestazione). Colonna numerica = maggioranza di celle con cifre nelle altre righe dati. Parole senza cifre in colonne numeriche della prima riga diventano una riga `TableHeader` prima, la riga dati tiene le altre celle ("" nelle colonne spostate). Aggiunta (non nel prompt, emersa dal live su R2/R5): se la prima riga non ha alcuna cifra, l'intera riga è l'intestazione (altrimenti restava una riga dati spuria "DESCRIZIONE" senza importi).
- `<rhed>`: la riga è intestazione solo se tutte le sue celle piene sono `<rhed>`; `<rhed>` seguito da `<fcel>` è una riga dati (intestazione di riga, non di colonna).
- Fusione: l'ordine è quello di lettura del modello dentro ciascun tile e per tile dall'alto (non un riordino per y: un blocco con etichetta e importo affiancati non va spezzato). Oltre alla regola di prompt ho aggiunto un salvataggio: una riga che il taglio scarterebbe da entrambi i tile (stesso testo normalizzato, |Δcentro| < 0,5×altezza) è tenuta una volta. Righe senza box: tenute; layout `Incomplete` se possono stare in sovrapposizione (ancorate al box vicino, o sconosciute).
- Opzioni: sezione `Extraction:Transcription` (`MaxAspect` 1..10, default 1,4; `OverlapPixels` 0..512, default 96), validate. Nessun appsettings aggiunto (default). `HarnessReceiptExtractor(AiHarness, ReceiptExtractionBudget? = null)`; la DI passa il budget singleton.

## Modifiche
- `Extraction/ReceiptLayoutReader.cs`: parser OTSL a celle, ruoli, qualità, tolleranza 1005.
- `Extraction/ReceiptExtractionTiles.cs`: `TryReadSize`, `CropBands`, `TileLayout`, `ReceiptTranscription` (`ReadAsync`, `Merge`).
- `Extraction/ReceiptExtractionBudget.cs`: `ReceiptTranscriptionOptions` (+ `TranscriptionBand`), `Transcription` sul budget, `TilesFor`, `CallsFor`, overload per lista di tile.
- `Extraction/ReceiptExtractorStage.cs`: `HarnessReceiptExtractor` con sotto-tile; budget e `remaining` per segmento secondo i tile.
- Test: nuovi `ReceiptLayoutReaderTests.cs`, `ReceiptTranscriptionTests.cs`; estesi `ReceiptExtractionBudgetTests.cs` (+ tile, piano, configurazione), `ReceiptExtractionTests.cs` (2 test integrati su segmenti alti con budget e tetto; helper `StartPagesAsync` con larghezza/altezza opzionali).
- Modifiche a test condivisi o altrui, minime: `IdentityHttpTests.cs` (host di test: `Extraction:Transcription:MaxAspect=5`, perché le immagini sintetiche stretta 220 px stanno per segmenti, non per foto: i numeri di budget dei test esistenti restano invariati, nessuno indebolito); `ReceiptReferenceAssemblerTests.cs` (UNA riga: l'InlineData `[0,0,1001,10]` diventa `[0,0,1006,10]` perché 1001 ora è valido; il caso 1001 è coperto in `ReceiptLayoutReaderTests`). Nessun altro cambiamento in quel file: X2-B2 può rebasare senza conflitto salvo quella riga.
- Contratti: nessuno modificato (usati `AiLayoutLine`, `AiBoxQuality`, `AiLayoutRole` già committati). Nota per X2-B2: oggi le righe tabella arrivano con `Role`, `Cells` e `Quality`; le righe di una lista (`list`) arrivano come `Text`.

## Test ed evidenze
| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| `run-tests.ps1 -Name x2a` (suite completa) | container SDK 10.0.404 + PostgreSQL 18.7 | 0 | PASS | 376/376 (baseline 335, +41), log in `A2\full2.log` privato |
| stesso con filtro Layout/Transcription/Budget/ReferenceAssembler (prima della modifica "riga senza cifre") | idem | 0 | PASS | 76/76 |
| Live Sparky, solo trascrizione (progetto console privato in `A2\live`, compila i sorgenti del worktree; refiner identità) | LFM2.5-VL-3B-GGUF, `receipt-layout-v1`, temperatura 0, thinking off | 0 | PASS | `A2\live\calls.jsonl`, `out-*.txt`, `raw\` (privati) |

Live (modello LFM2.5-VL-3B-GGUF, contratto `receipt-layout-v1`, 14 chiamate, tutte HTTP 200, finish stop). Righe fisiche verificate sulle immagini (insegna A da BRIEF, R2 e R5 guardate a vista; R1/R3/R4 non riconteggiate: segmento unico, come oggi).

| Scontrino | Segmento | Chiamate (tile) | Righe tabella lette / fisiche | Totale con importo | Geometria | Token in/out per chiamata, durata |
|---|---|---|---|---|---|---|
| insegna A webp | 1080x1920 -> 2 tile da 1008 | 2 | 13 / 13 (9 articoli incl. sacchetto + 4 annotazioni) | sì (importo come regione separata vicina) | intestazione y 0,234 (vera ~0,245), prima riga 0,255 (~0,265) | 1452/458 7,9 s; 1452/651 9,6 s |
| R6 (stesso scontrino ritagliato) | 1080x1920 -> 2 | 2 | 13 / 13 | sì | idem | 1452/458 7,2 s; 1452/650 9,7 s |
| R2 | 1080x1920 -> 2 | 2 | 14 / 14 (9 articoli + 5 annotazioni), intestazione riconosciuta, 9/9 importi | sì | righe entro ~0,006 dal vero (bibita 0,440 vs ~0,435) | 1452/654 9,8 s; 1452/602 8,6 s |
| R5 | 1080x1920 -> 2 | 2 | 35 / 35 righe di tabella (incl. 9 sconti) ma 1 importo perso al taglio (letto dalla tile bassa, che lo omette) | sì | righe regolari | 1452/1212 17,6 s; 1452/931 13,3 s |
| R4 | 1536x2048, 1 tile | 1 | invariato rispetto a oggi | sì | invariata | 1960/1757 25,6 s |
| R1 | 1536x2048, 1 tile | 1 | invariato (tabella a una cella per riga) | sì | invariata | 1960/558 9,3 s |
| R3 | 1536x2048, 1 tile | 1 | regioni di testo per riga (nessuna tabella), come oggi | sì | invariata | 1960/1961 28,6 s |

Confronto con la trascrizione intera attuale (stesse immagini, risposte byte-identiche di fase 1 rianalizzate col nuovo parser, più una chiamata intera R6):
- insegna A intero: 12 righe su 13 (manca il sacchetto), totale senza importo, intestazione fusa nella prima riga, y della tabella spostata di circa +0,09 (prima riga 0,346 vs ~0,265). 1 chiamata 2492/~1000 token, 14,4 s (R6 intero 2492/995, 14,4 s). Con tile: 13/13, totale con importo, y corrette, 2 chiamate, 2904 token in, circa 1110 out, circa 17 s.
- R2 intero: righe corrette ma tabella unica troppo alta (comprende totali e pagamenti) con y errate fino a circa +0,13 nelle righe in basso (bibita 0,571 vs ~0,435). Con tile y entro ~0,006.
- R1/R3/R4: invariati (una chiamata, stesso risultato).
- Limiti rimasti: gli importi sbiaditi (due bibita su insegna A) restano troncati (`0,`): sono del modello, non risolti qui. Overlap: provato 192 su R5 (2 chiamate, extra): peggio (una riga duplicata con testo letto diversamente da due tile e una riga mancante nel tile basso); resta 96. Il margine in alto del tile inferiore è la zona meno affidabile (righe lette parzialmente, valori scalati): la regola del taglio a metà sovrapposizione usa i tile inferiori in quella zona.
Test non eseguiti: frontend (non toccato), `api:check` (nessun cambio API). Live reale, nessun fake nel confronto.

## Blocchi/rischi
- Durata: più chiamate per segmento in sequenza (circa 8-18 s ciascuna): la scadenza del job (`DeadlineAt`) non è stata rivalutata; pagine alte con molti segmenti: (tile+1) chiamate ciascuno, max 7 segmenti a due tile con il tetto di 28 (21 chiamate), i restanti `BudgetExceeded` come oggi. Con `MaxCallsPerJob` minimo configurabile (8) un segmento a due tile (3 chiamate) potrebbe non entrare: il validate non lo vieta.
- Duplicati/mancanti al taglio dipendono dal modello: la fusione deduplica solo righe con stesso testo normalizzato; due letture diverse della stessa riga (OCR diverso) restano due righe (osservato con overlap 192).
- Il refiner (identità) è invocato anche sui segmenti a un tile: va bene finché rispetta il contratto "stesse righe, stesso testo".
- Conflitto possibile: la sola riga in `ReceiptReferenceAssemblerTests.cs` (vedi sopra) e la chiave di host test in `IdentityHttpTests.cs`.
- Dati reali solo in `A2\` (privato); nessun segreto, foto, testo di scontrino o endpoint in questo file o nei test.

## Ripresa
Prossimo passo atomico: il coordinatore integra il branch e verifica insieme a X2-B2 (che usa `Role`/`Cells`/`Quality`) e X2-C2 (refiner sulle tile); eventuale seconda lettura mirata della zona del taglio o degli importi sbiaditi è fuori da questo lavoro. Non rifare: misure di aspetto/overlap, replica live (dati in `A2\live`). Checklist: diff reviewed, tests recorded, secrets excluded, handoff persisted, coordinator notified a cura del coordinatore.
