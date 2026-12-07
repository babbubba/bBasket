# Handoff GEO-A / diagnosi geometria riquadri e selezione bidirezionale / subagente analisi

- Timestamp UTC: 2026-12-07T05:55Z
- Parent session ID / task packet path: sessione coordinatore OR12 post-chiusura; task packet inline (solo analisi)
- Handoff file destination and transfer to coordinator (source + canonical path): docs/handoffs/20261207-GEO-A-geometry-diagnosis.md (non committato)
- Active lock paths / claimed UTC: nessuno
- Autore/role (coordinator/subagent): subagente di analisi
- Requested / actual model ID and effort (Unknown if not exposed), profile, routing reason: claude-opus-5-5 / effort Unknown; analisi critica multi-file
- Escalation (prior attempts, cause, next model) / delegation count: nessuna / 0
- Usage metrics if exposed: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD (or uncommitted diff): dev, 518bfa8 → 518bfa8; unico file nuovo: questo handoff
- Assigned task, R IDs, gate, owner: GEO-A (diagnosi riquadri stimati e selezione sfalsata nella revisione scontrino), nessun gate
- Stato proposto: DONE candidate (analisi); nessuna modifica di codice
- Handoff precedenti consultati: nessuno specifico (TASKBOARD riga EV-TOT1)
- Spec/ADR e versione consultate: solo i docstring del codice (ADR-36 citato nei sorgenti)

## Scope e risultato
Obiettivo: spiegare perché nella revisione (1) il riquadro evidenziato e l'articolo selezionato sono sfalsati di circa una riga, (2) lo scontrino corrente mostra una griglia fitta tratteggiata arancione e il precedente no, e proporre una strategia di correzione. Non-scope: nessuna correzione, nessuna chiamata AI, nessuna modifica di configurazione o dati.

Dati usati (privati, fuori Git, solo lettura): diagnostica di due estrazioni dello scontrino corrente (scontrino reale A, 27 righe articolo, 9 sconti, foto inclinata di circa 2°) e dello scontrino precedente (scontrino reale B, pubblicato). Nessun dato privato è riportato qui.

### Catena verificata
1. **Immagine.** La PWA carica il file così com'è: nessun ridimensionamento, nessuna compressione, nessun canvas (`receipt-capture.ts:72-136`). Entrambi gli originali sono WebP 1080×1920 da circa 60 KB, quindi già ricompressi prima dell'app (origine non verificata). Il server crea il derivato JPEG q90 con lato massimo 2400 e applica l'orientamento EXIF (`ReceiptImageDecoder.cs:56-72`). Qui il derivato è 1080×1920 e `encodedOrigin` vale 1, quindi le coordinate originali coincidono con quelle mostrate.
2. **Tile.** La pagina forma un solo segmento perché `ReceiptExtractionTiles.Plan` usa un'altezza massima pari a max(1024, 2·larghezza) = 2160. La suddivisione segue `ReceiptTranscriptionOptions.Plan` (`ReceiptExtractionBudget.cs:45-56`): con MaxAspect 1.4 e sovrapposizione di 96 px si ottengono t0=[0,1008) e t1=[912,1920), cioè 1080×1008 JPEG q90 (`ReceiptExtractionTiles.cs:79-96`). I tagli sono aritmetici e non tengono conto delle righe stampate.
3. **Uscita LFM.** Le righe singole hanno box per riga, accurati entro pochi pixel; li ho verificati con un overlay. Tabelle e liste hanno invece **un solo box per blocco**. Scontrino A, t0: tabella articoli [227,336,591,999] con 35 righe OTSL (intestazione più 34). Scontrino A, t1: tabella [241,0,592,207] con 11 righe e tabella pagamento con 18 righe. In totale 64 righe su 81 dei tile sono senza box proprio. Scontrino B: t0 ha un blocco `list` da 13 righe, t1 ha 26 righe tutte con box proprio.
4. **Lettura del layout.** `ReceiptLayoutReader.Parse` (`ReceiptLayoutReader.cs:62-75`, `Share` 192-197) divide il blocco in N strisce uguali, con larghezza piena della regione e qualità `Estimated`. L'intestazione spostata da `SplitMergedHeader` occupa una striscia, ed è corretto perché è anche una riga fisica. `Slots` (175-185) gestisce solo la «x» isolata; **una riga logica che occupa due righe fisiche non è modellata**.
5. **Raffinatore** (`ReceiptBoxRefiner.cs`). Gira su ogni tile (`ReceiptExtractionTiles.cs:147,159`). Ho portato `FindBands` in Python (`refsim.py`, sul profilo d'inchiostro calcolato in Chromium con la stessa maschera a contrasto locale) e l'ho eseguito sulla tabella di t0. Risultato: **36 bande pulite e tutte plausibili per 35 righe logiche**. La riga articolo 1 occupa due righe fisiche (descrizione più riga di dettaglio quantità «n. 6 × prezzo»). `SnapAll` richiede un numero di bande uguale al numero di righe (196-203). Nel caso parziale, con `bands.Count >= rows` il metodo restituisce null (riga 149): per costruzione una riga fisica «in più» lascia **l'intera regione** `Estimated`. Su t1 si ottengono 10 bande per 11 righe: la prima riga logica corrisponde alla riga tagliata dal bordo superiore del tile, e il prefisso regolare si interrompe su un salto senza banda fusa (righe 150-153), quindi anche qui resta null. Nei file `layout-refined` di A risultano 0 box cambiati; in B ne risultano 13 (`Refined`, bande = righe).
6. **Merge dei tile** (`ReceiptExtractionTiles.cs:196-288`). L'accoppiamento usa `SamePlace`, cioè la distanza dai centri dei box. Le strisce stimate derivano verso l'alto in t0 (fino a -1 riga) e verso il basso in t1 (+0,6…+0,8 righe, perché la prima riga è tagliata e c'è uno spazio prima del totale). Nella sovrapposizione la riga t0 k viene quindi accoppiata con la riga t1 k-1. Risultato: 3 conflitti `TileEconomicDisagreement` e 2 `TileReadDisagreement`, un **articolo duplicato** nella bozza (stessa descrizione, senza importo, anomalia `UnreadAmount`) e anomalie `TileMergeConflict`. È un errore logico causato dalla geometria.
7. **Coordinate.** La catena tile → segmento (`ToSegment`, 438-449) → originale (`ToOriginal`, 98-115) → DTO `originalBox` → `displayBox` (`receipt-evidence.ts:37-53`) è coerente: qui è identità con offset/scala. Nessun errore di conversione.
8. **Associazione nella UI.** La selezione passa per id e non per indice: `lineSources[lineIdentityId].fragmentIds` → `evidence.fragmentId` → box (`receipt-evidence.ts:115-144`). Il click su un riquadro porta a `mark.lines` → `select.emit` (162-169) → `chooseLine(key)` (`receipt-detail.ts:425-428, 625`). Nei dati di A ogni riga cita esattamente il frammento della propria riga logica e nessun frammento è citato da più righe. **L'associazione logica è corretta; lo sfasamento è solo nella posizione del box.**

### Perché la selezione cade sulla riga successiva (calcolato)
Tabella t0: regione da 338,7 a 1007,0 px, passo stimato 19,09 px. Righe fisiche misurate: intestazione a 350,5, poi 36 righe fino a 1000,5, con passo reale di circa 18,57 px. Per la riga logica k≥2 la riga fisica è k+1. Scarto stimato meno reale ≈ −20,8 + 0,52·k px.
- Riga articolo 1 (due righe fisiche), striscia [357,8; 376,9]. Copre la parte bassa dell'intestazione, che a destra è più in basso di circa 10 px per l'inclinazione, e la parte alta della prima riga fisica. L'utente vede quindi evidenziata l'intestazione.
- Riga logica k=2 (articolo 2), striscia [376,9; 396,0]. Cade sulla seconda riga fisica dell'articolo 1, cioè la riga di dettaglio quantità a 387-399. Conferma la segnalazione dell'utente.
- Riga logica k=19 (articolo 14), centro stimato 710,9 contro reale 729. La striscia cade sulla riga fisica dell'articolo precedente, a 711.
- Lo scarto decresce: circa 1 riga in alto, 0,6 al centro, 0,15 in fondo a t0; in t1 cambia segno. **Un offset fisso di una riga sarebbe sbagliato** su gran parte delle righe.
- Cliccando sulla riga stampata X si colpisce la striscia della riga logica X+1, che è l'articolo successivo; se quella riga è uno sconto non si seleziona nulla. Le due direzioni sono coerenti tra loro perché entrambe usano lo stesso box sbagliato.

### Colori e griglia (come implementato)
- Stile base `receipts.css:175-193`. Esatto (`Detected`/`Refined`): bordo pieno verde 1px #227240; al passaggio o alla selezione 2px con riempimento verde. Stimato: bordo tratteggiato 2px #946012 con riempimento ambra.
- Nella finestra di revisione l'override `receipt-detail.css:125-138` cambia tutto. Esatto: bordo pieno **grigio** (`--color-control-border`, #78716c chiaro / #737373 scuro) con riempimento bianco al 5%. Stimato: tratteggio **arancione scuro** #9a3412 con riempimento arancione al 10%. Selezionato: bordo #9a3412 con riempimento arancione al 33%. Con `marks-muted` i riquadri sono nascosti.
- I riquadri con estrazione esistono solo nella bozza (`receipt-detail.html:502-506`); da pubblicato si vede solo la foto. Il verde quindi non compare oggi nella revisione, nemmeno al passaggio del mouse, perché l'override ha specificità (0,3,1) contro (0,3,0). Ricavato dal sorgente, non verificato nel browser. Le due estrazioni sono dello stesso giorno con lo stesso build.
- `Detected` e `Refined` hanno lo stesso stile; il colore indica solo «preciso / stimato». Lo scontrino A disegna 76 riquadri: 59 tratteggiati e 17 pieni. Le strisce stimate sono adiacenti (ognuna inizia dove finisce la precedente) e larghe quanto la tabella, da cui la griglia continua. Vengono disegnati anche frammenti non citati da righe: intestazione, sconti, totali, tabella pagamento. Lo scontrino B disegna 45 riquadri tutti pieni grigi (32 `Detected`, 13 `Refined`), quindi senza griglia.

### Associazione sconti / dettagli
- La riga di dettaglio quantità qui è stata fusa da LFM nella riga articolo: logicamente è corretta, sbagliata solo la geometria.
- Gli sconti non sono mai collegati all'articolo. L'interprete emette `Discount` con `parent` null. `ReceiptReferenceAssembler.cs:291-295` crea comunque l'adjustment con `LineSequence` null, e `parent` è usato solo per le note (580-586). Il mapper supporterebbe il collegamento (`ReceiptExtractionMapper.cs:267`). `ReadLineSources` (146-155) espone solo componenti con riga, quindi i riquadri degli sconti non hanno una riga da selezionare e selezionare un articolo non evidenzia il suo sconto.

### Limiti dell'algoritmo attuale
1. La divisione in parti uguali presuppone righe logiche = righe fisiche, passo costante e nessuna inclinazione.
2. Il raffinatore accetta solo il conteggio esatto o il caso «bande fuse». Una riga fisica in più (articolo su due righe, riga non letta, riga tagliata dal tile) o in meno lascia stimata l'intera regione.
3. Il profilo orizzontale è calcolato su tutta la larghezza della regione: un'inclinazione di 2° su circa 390 px sposta di circa 12 px (2/3 del passo). Qui le righe sono ancora separabili, con più inclinazione o curvatura si fondono. I box sono solo rettangoli allineati agli assi.
4. Le soglie della maschera d'inchiostro sono fisse (media > 120, scarto 40): non sono state provate su stampe sbiadite.
5. Il taglio dei tile è a pixel fisso con 96 px di sovrapposizione (circa 5 righe); la riga tagliata dal bordo produce celle sfalsate.
6. Il merge accoppia per centri stimati.
7. Con il lettore JSON (VLM cloud) ogni box è sempre `Estimated`, quindi dipende interamente dal raffinatore.
8. La UI disegna tutto con due soli stili.

### Strategia di correzione proposta
A. **Raffinatore: allineamento invece del conteggio esatto** (`ReceiptBoxRefiner.cs`, backend, Sol).
- Programmazione dinamica monotona tra righe logiche e bande. Ammette: 1↔1; 1↔2..3 bande consecutive (riga su più linee); banda senza riga (non letta o tagliata); riga senza banda (riga al bordo).
- Costo: residuo rispetto a un modello affine y = a + b·i stimato sulle bande, più indizi deterministici: una cella importo presente nella riga contro inchiostro nella colonna importi della banda (misurato: la colonna prezzi ha 35 bande, la descrizione 36); un pattern di dettaglio quantità come candidato a due bande.
- `Refined` solo con margine netto sul secondo miglior allineamento e residui sotto 0,35 del passo; altrimenti resta `Estimated`, con eventuale posizione affine migliore.
- Correzione dell'inclinazione: stima dell'angolo (massima varianza del profilo su ±3°, oppure offset delle bande tra strisce sinistra e destra, come nelle misure qui) e profilo su immagine raddrizzata, con box rettangolari che contengono la riga inclinata.
- Eventuali quadrilateri sono una fase 2: richiedono cambi a DTO e UI.

B. **Tile** (`ReceiptExtractionBudget.cs` Plan, `ReceiptExtractionTiles.cs` Merge).
- Tagli spostati sulle valli del profilo d'inchiostro, cioè tra due righe.
- La riga che tocca il bordo del tile va marcata e lasciata al tile che la vede intera.
- Nel merge, per le righe `Estimated` si allinea la sequenza dei testi nella sovrapposizione invece dei soli centri, rispettando la regola m7 «mai fondere per solo testo uguale».

C. **Associazione logica.**
- Collegare lo sconto all'articolo che lo precede almeno come evidenza visiva (analogo a `lineAnnotations`, con le stesse barriere dell'assembler), senza toccare il ledger.
- Collegarlo anche nel ledger (`LineSequence`, IncludedInOther/Counted) cambia la semantica economica e richiede una decisione del coordinatore o ADR.

D. **UI** (`receipt-evidence.*`, `receipt-detail.css`, `receipts.css`, Terra).
- Dare piena evidenza ai riquadri delle righe e della riga selezionata (articolo, nota, sconto collegato).
- Riquadri stimati ristretti in verticale e mostrati senza griglia (solo selezionato o al passaggio).
- Legenda allineata ai colori reali; rimuovere o riallineare il verde base, non più raggiungibile.
- Uno stile distinto per `Refined` è facoltativo.

**Accoppiamento con EV-TOT1.** Il totale è stampato in caratteri grandi. Dentro una tabella rompe il passo uniforme: in t1 lo spazio prima del totale contribuisce alla deriva. Quando è un blocco titolo ha un box `Detected` ma può perdere l'importo. Il rilevatore di righe e colonne di A può fornire il segnale «inchiostro nella colonna importi oltre l'etichetta» per un'anomalia o una rilettura mirata del ritaglio. Non può ricostruire il testo.

**Rischi.** Un `Refined` sbagliato riduce la tolleranza spaziale da 0,50 a 0,10 (`ReceiptSpatialRules.cs`) e può produrre un Verified o un Conflict falso: servono soglia di unicità e test sintetici (immagini generate inclinate, con righe su due linee e righe tagliate; mai foto reali). Il cambio del merge tocca l'idempotenza delle estrazioni rielaborate: le versioni di contratto e spaziali vanno aggiornate.

**Stima di massima.** A: 2-3 giorni. B: 1-2 giorni. C (solo evidenza): 0,5-1 giorno, più la decisione sul ledger. D: 0,5-1 giorno.

## Modifiche
Nessuna modifica a codice, configurazione, impostazioni AI o dati. Unico file nuovo: questo handoff. Script e immagini di lavoro sono in /tmp/claude-1000/-home-babbubba-repos-personal-bBasket/7dffc30a-e4e9-467b-be77-896ab277a19f/scratchpad/geo-a/: dump.py, assoc.py, bands.py, refsim.py (porting di FindBands/SnapAll), profile.html, overlay.html, crop-*.png. Contengono dati privati, sono fuori dal repo e non vanno copiati.

## Test ed evidenze
| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| python3 -I dump.py su layout parsed/refined/merged (A, B) | Python 3 stdlib | 0 | A: 0 box raffinati, 59 Estimated / 17 Detected; B: 13 Refined, 32 Detected | output console |
| python3 -I assoc.py sul DTO API (A) | stdlib | 0 | 27 righe, 1 frammento ciascuna, nessun frammento condiviso, 0 lineAnnotations | output console |
| chromium --headless profile.html + refsim.py, tabella t0 e t1 | Chromium locale, maschera identica (raggio 11) | 0 | t0: 36 bande / 35 righe → SnapAll null, ramo `bands.Count >= rows` null; t1: 10 bande / 11 righe → prefisso senza banda fusa → null | output console |
| chromium --screenshot overlay.html (ritagli) | Chromium locale | 0 | strisce sfasate come calcolato; box Detected accurati | crop-top/mid/head.png (scratch) |
| webpsize.py | stdlib | 0 | originali 1080×1920 WebP circa 60 KB | output console |

Non eseguiti:
- test .NET/Angular: analisi senza modifiche;
- verifica nel browser dei colori su app in esecuzione: dedotti dal CSS;
- ricostruzione esatta dei tile JPEG: il profilo è calcolato sul WebP decodificato, quindi può differire di qualche pixel, ma le conclusioni sul conteggio non cambiano;
- prima estrazione di A: stessa uscita LFM della seconda, non approfondita oltre il confronto dei blocchi.

## Blocchi/rischi
Nessun blocco. Restano da decidere:
- collegamento degli sconti nel ledger o solo come evidenza;
- introduzione di quadrilateri nel contratto API.

## Ripresa
1. Task backend A+B (raffinatore ad allineamento più tagli dei tile sulle valli più merge per sequenza) con fixture sintetiche.
2. Task UI D.
3. Decisione C.
4. Rielaborare lo scontrino A e confrontare il diagnostico. Non rifare questa analisi.

Checklist: diff verificato (solo handoff), test registrati, segreti e dati privati esclusi, handoff scritto, coordinatore da notificare.
