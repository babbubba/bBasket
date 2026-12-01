# Handoff X2-C / geometria e bounding box / subagente (fase 1, sola analisi)

- Timestamp UTC: 2026-12-01 (sessione 14:30–16:30 circa)
- Parent session ID / task packet path: coordinatore X2, brief privato `pipeline-20261201/BRIEF.md` (fuori Git)
- Handoff file destination and transfer to coordinator (source + canonical path): `docs/handoffs/20261201-X2-C-geometry.md` nel worktree `bBasket-x2`
- Active lock paths / claimed UTC: nessuno
- Autore/role: subagente X2-C
- Requested / actual model ID and effort: Unknown (non esposto)
- Escalation / delegation count: nessuna / 0
- Usage metrics: NOT AVAILABLE per i token dell'agente. Chiamate Sparky registrate più sotto.
- Branch/worktree, start HEAD, end HEAD: `feature/x2-acquisition-fixes`, worktree `bBasket-x2`; nessun commit; unica modifica tracciata o nuova: questo handoff
- Assigned task, R IDs, gate, owner: analisi geometria bbox (A backend / B frontend); nessun gate
- Stato proposto: DONE candidate per la fase 1 (analisi). Nessuna correzione applicata.
- Handoff precedenti consultati: `docs/evidence/20261130-T02-T18-bbox.md`
- Spec/ADR e versione consultate: AGENTS.md (baseline 3.4)

## Scope e risultato

Obiettivo: spiegare perché i riquadri della revisione PWA sono stretti e disallineati rispetto alle righe stampate, separando geometria prodotta dal backend e visualizzazione frontend. Non-scope: modifiche al codice, `dotnet build/test`, uso di `bbasket-personal`.

Fatti verificati (misure su ground truth privato annotato a mano con profilo di proiezione + righello; dettagli, immagini e overlay solo in `pipeline-20261201\C\`):

1. **Il frontend è corretto.** Su 3 configurazioni (desktop 1280 DPR 1 e 2, mobile 375 DPR 3) e 3 zoom (100, 170 dal flusso "seleziona riga", 200) la deviazione massima tra riquadro renderizzato e `originalBox` del backend è 0,02 px renderizzati. Larghezza immagine = zoom % del pannello, altezza proporzionale, `object-fit` non interviene. La conversione EXIF `displayBox` è l'inversa esatta di `ReceiptExtractionTiles.ToOriginal` (verificata per le orientazioni 2–8 sul codice; non provata dal vivo con una foto EXIF ruotata).
2. **Il backend produce coordinate errate sulla foto da 1080×1920.** Il modello (LFM, griglia 0..1000) emette un blocco `table` con bordo superiore errato di circa +0,078 dell'altezza (regione 334..486 invece di circa 256..482) e i blocchi di testo dell'intestazione spostati verso il basso di 16–50 px; il resto della pagina (QR, piè di pagina) è corretto. La chiamata è riprodotta bit a bit (2492 token in, 1000 out).
3. La ripartizione uniforme (`ReceiptLayoutReader.Share`) amplifica l'errore del bordo della regione su tutte le righe della tabella, ma, a regione corretta, introduce da sola errori piccoli: massimo 8 px (circa un quarto del passo righe) in 2 ripetizioni con regione corretta. Diventa un problema solo quando il numero di righe analizzate è diverso da quello delle righe fisiche (12 su 13 righe: 6/12 associazioni verticali errate in un controfattuale con regione corretta; con 13 su 13: 0/13).
4. **Il contratto dichiara come `Exact` anche le posizioni stimate**: `ReceiptExtractionMapper.cs:116-118` e `ReceiptExtractionWireMapper.cs:97-99`. La UI (`receipt-evidence.ts:173`) disegna quindi tutti i riquadri come precisi (bordo pieno verde, zoom 170 invece di 120) e ci scrive sopra "posizione stimata". Il bordo tratteggiato "incerto" non appare mai.

Metriche (IoU contro il riquadro stretto del testo; "assoc." = centro del riquadro su una riga fisica diversa da quella giusta):

| Foto / variante | Frammenti valutati | IoU mediana | IoU ≥ 0,50 | Errori assoc. verticale |
|---|---:|---:|---:|---:|
| A (discount 1080×1920), bozza attuale | 36 | 0,102 | 11/36 (31%) | 18/36 |
| A, solo box stimati (12) | 12 | 0,000 | 1/12 | 10/12 |
| A, solo box rilevati (24) | 24 | 0,482 | 10/24 | 8/24 |
| R1 (bar), bozza attuale | 22 | 0,815 | 18/22 | 0/22 |
| R1, solo stimati (9) | 9 | 0,513 | 5/9 (IoU verticale ≥ 0,5: 9/9) | 0/9 |
| R3 (ipermercato), prime 30 righe annotate di 76 frammenti | 30 | 0,828 | 29/30 | 0/30 |

R1 e R3 sono accurati: nelle righe stimate di R1 l'errore verticale è 4–7 px e il basso IoU dipende dalla larghezza (la ripartizione usa la larghezza dell'intera regione anche per righe corte).

Ripetizioni controllate sulla stessa foto A (chiamata diretta LFM, stesso contratto `receipt-layout-v1`, temperature 0; metodo di calcolo identico, parser `ReceiptLayoutReader` portato in JS e verificato sulla bozza reale: stessi 36 frammenti, stesse metriche):

| Variante | Token in/out, durata | IoU mediana | ≥ 0,50 | Assoc. errate | Note |
|---|---|---:|---:|---:|---|
| Intera 1080×1920 (produzione) | 2492 / 1000, 14,8 s | 0,102 | 11/36 | 18/36 | regione tabella errata |
| Intera, lato lungo 1280 (720×1280) | 950 / 1012, 30,3 s | 0,716 | 27/37 | 0/37 | geometria corretta, ma importi persi nella tabella e nel totale |
| Ritaglio alto 1080×1000 (come un segmento) | 1452 / 460, 7,1 s | 0,702 | 18/22 | 0/22 | geometria e testo corretti, 13 righe su 13 |
| Intera, stesso prompt più una frase "una regione per riga" | 2519 / 1037, 15,5 s | 0,553 | 20/37 | 4/37 | tabella ancora emessa, ma ora con regione corretta; intestazione ancora spostata |

Interpretazione (ipotesi, da non dare per accertata): la geometria di LFM su questa foto è instabile: un cambio minimo di prompt o di risoluzione sposta il bordo della regione di 0,08. Il codice non può fidarsi delle coordinate del modello come "esatte".

Prototipo di affinamento deterministico a bande di inchiostro (JS, stessa logica realizzabile con SkiaSharp già in `bBasket.Infrastructure.csproj`): proiezione orizzontale con soglia a contrasto locale, picchi/valli, aggancio di ogni riquadro alla banda vicina (solo se lo scarto è ≤ 0,75 del passo), estensione orizzontale dalle corse di inchiostro nell'intervallo x del modello.

| Caso | IoU mediana prima → dopo | ≥ 0,50 prima → dopo |
|---|---|---|
| A ritaglio alto (22) | 0,702 → 0,813 | 18/22 → 22/22 |
| A lato lungo 1280 (37) | 0,716 → 0,799 | 27/37 → 31/37 |
| A prompt con frase (37) | 0,553 → 0,791 | 20/37 → 27/37 |
| R1 (22) | 0,815 → 0,887 | 18/22 → 17/22 (righe stimate peggiorano per bande fuse sulla carta stropicciata) |
| R3 (30) | 0,828 → 0,807 | 29/30 → 29/30 |
| A bozza attuale | nessun miglioramento | 11/36 → 12/36; assoc. errate 18 → 19 |

Conclusione sul prototipo: l'aggancio corregge solo scarti inferiori a circa mezzo passo di riga (utile come rifinitura) e non può recuperare la bozza attuale (scarti fino a 4 righe). Con scarti vicini a un passo aggancia in silenzio la riga sbagliata, quindi soglia al massimo 0,5 e controllo di coerenza (larghezza dell'inchiostro, numero di bande nella regione) prima di dichiarare un box come rifinito.

Il formato nativo non fornisce coordinate di cella o riga: l'OTSL ha solo gli angoli della regione (`<fcel>` senza coordinate), e il blocco `list` idem. Le coordinate di riga vere sono ottenibili solo se il modello emette un blocco per riga (come in R3).

Criteri acceptance: nessuno formale; tutti i punti dell'incarico svolti. Non eseguito: foto con EXIF ruotato dal vivo; R2/R4–R6; verifica con più foto discount.

## Modifiche

Nessuna al repository salvo questo file. Proposta (non applicata) a cura del coordinatore, con ownership:

1. `src/backend/bBasket.Infrastructure/Extraction/ReceiptLayoutReader.cs` e `Ai/AiTypes.cs` (`AiLayoutLine`, `AiBoundingBox`): aggiungere la qualità del box `Detected` (blocco a riga singola) o `Estimated` (quota uniforme di un blocco multi-riga). Contratto interno, non cambia il formato LFM.
2. `Extraction/ReceiptExtractionMapper.cs:116-118` e `ReceiptExtractionWireMapper.cs:97-99`: smettere di scrivere `Exact` per i box; scrivere `Detected`/`Estimated` (e `Refined` se presente). Il tipo `ReceiptFieldEvidence.ReadStatus` esiste già come stringa: nessuna migrazione DB (review JSON). Aggiornare l'OpenAPI e `types.gen.ts` se lo stato diventa un enum.
3. Frontend (owner UI/review): `receipt-evidence.ts:173` (`exact` solo per `Detected`/`Refined`), `receipt-evidence.html:10,28,45-46` (testi e stile per tre livelli), zoom 120 per i box non precisi, e non centrare/zoomare in modo preciso su un `Estimated`. Nessuna correzione CSS: il rendering è già fedele.
4. Opzionale, dopo decisione sull'architettura: (a) nuovo passo `ReceiptGeometryRefiner` con SkiaSharp su `ReceiptExtractionTiles.Crop`, con soglia ≤ 0,5 passo e quality `Refined`; (b) ridurre `maxHeight` di `ReceiptExtractionTiles.Plan:15` (oggi `max(1024, larghezza×2)`, quindi nessuna suddivisione per 1080×1920) per avvicinare i segmenti a una proporzione di circa 1:1, con costo di 2 chiamate per segmento e gestione delle sovrapposizioni esistente; (c) rendere `SameVisualRow` in `ReceiptReferenceAssembler.cs:289`, che usa i box per decidere l'allargamento dei riferimenti, indifferente ai box `Estimated`.
5. Test/fixture sintetiche: tabella con righe di altezza non uniforme (testata + righe + annotazioni) e regione dichiarata errata di ±0,08; verifica che ogni box di una tabella multi-riga sia `Estimated` e che il numero di righe analizzate inferiore a quello fisico non produca box `Detected`. Test frontend: `exact` e stile dipendono dalla qualità, non da `Exact` generico. Snapshot di rendering a 100 e 170 % con 3 box di qualità diversa.

## Test ed evidenze

| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| `node live-extract.mjs` (foto A via PWA, stack isolato `bbasket-nutrition-live-4dad57ca`) | codice 02ac785, Sparky live | 0 | OK, 70,9 s, 6 righe | stesso esito della bozza personale (stessi 36 frammenti, stesse box) |
| `node fe-measure.mjs` | Chrome headless, 3 viewport × 3 zoom | 0 | OK | deviazione massima 0,02 px; screenshot in `C\fe-dpiu\` |
| `node lfm-call.mjs` × 4 | LFM2.5-VL-3B su Sparky | 0 | OK | vedi tabella ripetizioni; log in `C\calls.jsonl` |
| `node metrics.mjs`, `layout-sim.mjs`, `refine.mjs` | Node | 0 | OK | `C\geometry-summary.json`, `C\m-*.json` |
| `dotnet build/test` | non lanciato | NOT RUN | NOT RUN | vincolo del brief (altri agenti sul worktree) |

Chiamate modello (nessun benchmark indiscriminato): 4 chiamate dirette al trascrittore LFM (specialista ReceiptTranscriber, contratto `receipt-layout-v1`, token e durate nella tabella) più 1 esecuzione completa via PWA nello stack isolato (trascrittore, estrattore Qwen, risolutore prodotti). Stack isolato avviato e poi fermato (`docker compose stop`, volumi conservati). `bbasket-personal` non toccata. Configurazione Sparky invariata.

Overlay diagnostici privati (HTML e PNG, ID frammento e scarto verticale in px sopra la foto, verde = ground truth, blu = rilevato, arancio tratteggiato = stimato, magenta = affinato): `pipeline-20261201\C\overlay-dpiu-current.png` (bozza attuale), `overlay-dpiu-topcrop.png`, `overlay-dpiu-perline-prompt.png`, `overlay-r1-current.png`, `overlay-r3-current.png`. Ground truth: `C\gt-dpiu.json`, `gt-r1.json`, `gt-r3.json`.

## Blocchi/rischi

- Una sola foto problematica (A). Che la risoluzione o il prompt basti a correggere la geometria in generale non è dimostrato; R1 e R3 a 1536×2048 sono accurati anche senza interventi. La diagnosi del perché LFM sbagli resta ipotesi.
- Il ground truth è annotato a mano con aiuto deterministico: errore stimato di 2–3 px sulle righe; R3 annotato solo per le prime 30 di 76 righe.
- L'affinamento a bande è un prototipo: peggiora R1 (carta stropicciata, bande fuse) e non è pronto per la produzione senza controlli di coerenza.
- Effetto collaterale non misurato: `SameVisualRow` (`ReceiptReferenceAssembler.cs:289`) decide gli allargamenti dei riferimenti con questi box.
- Un `document.currency` usa il box di un frammento di tabella come evidenza (la riga con l'importo del primo articolo): conseguenza della stessa assegnazione evidenza per frammento.
- Ownership liberata: nessun file occupato.

## Ripresa

Prossimo passo atomico: il coordinatore decide la qualità del box nel contratto (`Detected`/`Estimated`/`Refined`), assegna backend (punti 1–2) e UI (punto 3); poi eventuale spike con segmenti più bassi o affinatore. Non rifare: l'analisi del rendering frontend (fedele a 0,02 px) né le chiamate LFM già registrate in `C\calls.jsonl`. Checklist: diff reviewed (nessun diff), tests recorded, secrets excluded, handoff persisted, coordinator notified. Il coordinatore aggiorna board/LATEST; subagente non li modifica.
