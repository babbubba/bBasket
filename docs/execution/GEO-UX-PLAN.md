# Piano — geometria degli scontrini e revisione compatta degli articoli

Stato: **APPROVATO** dal committente il 2026-12-07. Decisioni, contratti condivisi e stime ricalibrate in [GEO-UX-CONTRACTS](GEO-UX-CONTRACTS.md).

Analisi di supporto, tutte senza dati privati:
- [GEO-A: diagnosi geometria e selezione](../handoffs/20261207-GEO-A-geometry-diagnosis.md)
- [GEO-B: tecnologie di preprocessing e spike](../handoffs/20261207-GEO-B-preprocessing-tech.md)
- [GEO-C: UX degli articoli e misure](../handoffs/20261207-GEO-C-items-ux.md)
- [Mockup compatto (dati sintetici)](../design/receipt-review-compact-mockup.html)

Le diagnostiche e le foto reali usate per l'analisi restano private, fuori Git.

## 1. Diagnosi del disallineamento

Il problema è di **precisione geometrica**, non di associazione logica né di indicizzazione.

- **La selezione passa per id, non per indice:** riga → frammenti citati → riquadri, e viceversa. Ogni articolo cita solo il frammento della propria riga e non ci sono frammenti condivisi.
- **LFM restituisce un solo riquadro per l'intera tabella articoli:** 64 righe su 81 nei due tile. Il reader lo divide in **strisce uguali**, una per riga letta (35), marcate «stimate».
- **Le righe stampate sono però 36**:
  - il primo articolo occupa due righe fisiche (descrizione più «n. 6 × 0,23»);
  - la foto è inclinata di circa 2° e la carta è curva;
  - il passo reale è 18,6 px contro i 19,1 px stimati.
- **Il raffinatore (`ReceiptBoxRefiner`) trova le 36 bande ma rinuncia**, perché accetta solo conteggi uguali o righe fuse. Tutta la tabella resta stimata.
- **Lo scarto non è costante:** circa una riga in alto, mezza al centro, quasi zero in fondo al tile 0, e cambia segno nel tile 1. Un offset fisso sarebbe sbagliato.
- **Conseguenze logiche causate dalla geometria:**
  - l'unione dei due tile accoppia le righe per vicinanza dei centri stimati, quindi la riga k del tile 0 finisce con la k−1 del tile 1. Ne nascono un articolo duplicato senza importo e 3 disaccordi economici più 2 di lettura (`TileMergeConflict`);
  - **gli sconti non sono mai collegati al proprio articolo** (`LineSequence` null). Selezionando un articolo il suo sconto non si evidenzia, e cliccando uno sconto non si seleziona nulla.
- **Conversione delle coordinate** (tile → pagina → originale → schermo): verificata, nessun errore.

## 2. Significato dei colori

| Contesto | Preciso (Detected / Refined) | Stimato (Estimated) | Selezionato |
|---|---|---|---|
| Stile base (`receipts.css`) | verde pieno | ambra tratteggiato | verde |
| Revisione bozza (`receipt-detail.css`) | grigio pieno 1 px | arancione scuro tratteggiato 2 px, riempimento 10% | riempimento arancione |

Il colore indica **soltanto** se la posizione è affidabile o stimata. Detected e Refined hanno lo stesso stile. Il verde base oggi non compare in revisione: va rimosso o riallineato.

## 3. Perché i due scontrini appaiono diversi

| Scontrino | Riquadri | Precisi | Stimati | Effetto |
|---|---|---|---|---|
| Precedente | 45 | 45 (32 rilevati per riga da LFM, 13 raffinati) | 0 | riquadri grigi distinti, nessuna griglia |
| Corrente | 76 | 17 | 59 | strisce adiacenti larghe quanto la tabella → griglia continua |

Nel precedente il blocco multi-riga aveva tante righe lette quante stampate (13 e 13), quindi il raffinatore lo ha accettato. Inoltre la UI disegna anche frammenti non citati da nessuna riga (intestazione, sconti, totali, pagamento).

## 4. Limiti dell'algoritmo attuale

- **Divisione equidistante:** presuppone righe lette = righe stampate, passo costante e nessuna inclinazione.
- **Raffinatore:** solo corrispondenza esatta o righe fuse. Una riga in più o in meno lascia l'intera regione stimata.
- **Profilo d'inchiostro:** calcolato su tutta la larghezza e con soglie fisse. Con 2° di inclinazione lo spostamento arriva a circa 2/3 del passo; con 4–5° le righe si fondono.
- **Tile:** tagliati a pixel fisso, ignorando le righe; sovrapposizione di circa 5 righe.
- **Unione dei tile:** si basa sui centri stimati.
- **Riquadri:** solo rettangoli allineati agli assi.
- **Modelli cloud:** con loro tutti i riquadri sono stimati, quindi dipendono interamente dal raffinatore.
- **Immagini:** gli originali sono WebP 1080×1920 di circa 60 KB, con caratteri alti 12 px sullo scontrino lungo. La PWA non ridimensiona né comprime, quindi l'origine della ricompressione è da verificare (galleria, condivisione da app di messaggistica, impostazioni della fotocamera).

## 5. Confronto tecnologie (gratuite, locali, deterministiche)

| Opzione | Licenza | Esito |
|---|---|---|
| **OpenCvSharp4 4.13 + runtime `linux-x64.slim`** | Apache-2.0 | **Consigliata.** Dipende solo da libc/libstdc++. Verificata funzionante dentro l'immagine API reale (Ubuntu 24.04). Pesa circa 25 MB compressi. |
| SkiaSharp da solo (già presente) | MIT | Ha l'orientamento EXIF e il warp prospettico (differenza 1,5/255 rispetto a OpenCV). Mancano Otsu, soglia adattiva, morfologia, componenti connesse, omografia, remap, contorni e Hough: circa 300–450 righe da scrivere a mano. Fallback. |
| OpenCvSharp5 5.1 | Apache-2.0 | Troppo recente; da rivalutare per arm64. |
| Emgu CV / ImageSharp / Magick.NET | GPL o commerciale / split / Apache | Scartate (licenza, nessuna primitiva CV, solo deskew). |

Regole d'uso di OpenCV:
- non decodificare mai i byte caricati: si decodifica con SkiaSharp e si passano i pixel;
- fissare `SetNumThreads`;
- liberare esplicitamente la memoria nativa.

Risultati dello spike sui due scontrini reali:
- **Contorno a quattro angoli: fallito su entrambi**, perché gli scontrini lunghi escono dall'inquadratura.
- **Funzionano** maschera della carta, i due bordi laterali (errore 0,7–2,3 px) e la direzione delle righe.
- **Distorsione:** l'angolo delle righe ruota di 6–7° lungo lo scontrino. Bordi più direzione riducono il centro a ≤0,8°, mentre le estremità restano fino a 4–6°.
- **Conteggio delle righe:** migliora separando le righe fuse sugli spazi vuoti (72/76 e 38/39 righe AI abbinate), **anche senza** raddrizzare. Il raddrizzamento serve per allineare descrizione e prezzo lungo la larghezza.
- **Warp a tratti:** ha tagliato caratteri alle giunture, quindi va usato solo per mappare coordinate, mai per un'immagine destinata all'AI o all'utente.
- **Tempi:** 100–300 ms per pagina (ottimizzato), picco di 225 MB del processo.

## 6. Proposta architetturale di preprocessing

- **Interfaccia interna unica:** `IReceiptGeometryAnalyzer` (OpenCvSharp4 slim dietro, previo ADR).
- **Posizione nella pipeline:** dopo `ReceiptImageDecoder` e prima del tiling. L'originale e il derivato attuale restano **immutati**.
- **Derivato normalizzato:** salvato solo se **tutti** i controlli di qualità passano; altrimenti si usa il derivato attuale, registrando il motivo.
- **`PageGeometry` versionata per pagina:**
  - stato Applied/Skipped/Rejected con motivo;
  - matrice 3×3 derivato → normalizzato e la sua inversa;
  - dimensioni e crop;
  - metriche;
  - in fase B, le righe fisiche come quadrilateri.
- **Catena delle coordinate:** originale → EXIF → scala → derivato → omografia → normalizzato → tile. Sono matrici 3×3 composte; il round-trip deve restare sotto 0,5 px.
- **Evidenze:** restano **rettangoli** nello spazio normalizzato. Con la matrice non si perde nulla, quindi non cambia lo schema. I quadrilateri si calcolano solo quando si disegna sull'originale. La UI mostra il normalizzato e offre un toggle verso l'originale.
- **Controlli di qualità:**
  - carta fra il 15% e il 95% del fotogramma;
  - bordi con almeno l'80% di inlier;
  - angolo fra i bordi ≤6°;
  - rapporto delle larghezze fra 0,75 e 1,33;
  - angolo righe rilevato in almeno 2 fasce;
  - dispersione degli angoli non peggiorata, centro ≤1°.
- **Crop:** solo all'esterno dei bordi carta, con margine di almeno il 2%; solo orizzontale se la carta tocca il bordo del fotogramma; mai upscaling.
- **Mai:** warp non lisci, né contrasti che tagliano i tratti sbiaditi.
- **Fasi:**
  - **A:** orientamento, bordi, crop, deskew e prospettiva.
  - **B:** modello unico delle righe fisiche, che alimenta e sostituisce le bande del raffinatore.
  - **C:** dewarp, **rinviata**: lo spike mostra che A+B allineano già il centro dello scontrino.

## 7. Strategia di correzione dei riquadri

1. **Allineamento ordinato.** Il raffinatore passa da «conteggio esatto» a un allineamento ordinato (programmazione dinamica) fra righe lette e bande stampate:
   - casi ammessi: 1↔1, riga su 2–3 bande, banda non letta, riga al bordo del tile senza riscontro;
   - costo: scarto da un modello lineare del passo, più indizi deterministici (inchiostro nella colonna importi, pattern di dettaglio quantità «n. × »);
   - «Refined» solo se la soluzione migliore stacca nettamente la seconda e lo scarto resta sotto 0,35 del passo; altrimenti la riga resta stimata.
2. **Profilo d'inchiostro per fascia,** dopo aver stimato l'angolo locale (±3°) o sull'immagine normalizzata della fase A, con QR e loghi filtrati.
3. **Tile:**
   - tagliare nello spazio bianco fra due righe;
   - una riga al bordo appartiene al tile che la vede intera;
   - unire le righe stimate per **sequenza** dei testi e non solo per centri, mantenendo la regola «mai fondere per solo testo uguale».
4. **Sconti, note e dettagli quantità.** Collegarli all'articolo come evidenza visiva (come le annotazioni), **senza toccare il ledger**. Il collegamento economico nel ledger cambia la semantica: decisione o ADR separati.
5. **Rischio.** Un «Refined» sbagliato riduce la tolleranza spaziale da 0,50 a 0,10 e può produrre una verifica falsa. Per questo servono la soglia di unicità e i test su immagini **sintetiche** (inclinate, righe su due linee, righe tagliate), mai foto reali. Le versioni delle regole spaziali e del contratto di tiling vanno incrementate.
6. **Legame con EV-TOT1.** Il rilevatore di colonne può segnalare «inchiostro nella colonna importi oltre l'etichetta» del totale letto come titolo. Produce un'anomalia, oppure una rilettura mirata solo se approvata; non ricostruisce testo.
7. **Usabilità** (separata dalla geometria):
   - evidenza piena solo per la riga selezionata, per la riga sotto il puntatore e per i loro sconti o note;
   - riquadri stimati ridotti a un segno a margine o a una banda sottile, con l'etichetta «posizione stimata», senza griglia;
   - nessun disegno dei frammenti non citati;
   - legenda allineata ai colori reali.

## 8. Revisione compatta degli articoli

[Mockup](../design/receipt-review-compact-mockup.html) autonomo, con dati sintetici, tema chiaro/scuro e layout fino a 375 px.

**Desktop (compatto di default):**
- **Barra pagina da 44 px:** indietro, stato, insegna, Bozza/Pubblicato/Storico, indicatore «Lettura incompleta», menu «Altro».
- **Area di lavoro ad altezza fissa:**
  - immagine | splitter accessibile (25–65%, frecce, posizione ricordata) | voci, con **scroll indipendenti**;
  - barra persistente con Quadratura (Stampato · Calcolato · Δ) e i pulsanti Salva/Conferma; la conferma si apre in un popover con motivi bloccanti, spunta e motivo dello scostamento;
  - schede con conteggi, filtro «Da verificare N», navigazione ▲ i/N ▼.
- **Tabella delle voci:**
  - righe da 32 px nell'ordine dello scontrino;
  - celle modificabili inline;
  - icone di stato e chip AI/promo;
  - dettaglio espandibile di 100–140 px (testo stampato, «Confermo l'importo», anomalia, mostra nella foto, rimuovi).
- **Scorciatoie:**
  - Alt+↓/↑: riga successiva o precedente;
  - Alt+Shift+↓/↑: riga da verificare successiva o precedente;
  - Alt+Invio: apre o chiude il dettaglio;
  - Alt+F: filtro «Da verificare»;
  - Ctrl+S: salva;
  - Esc: chiude.
- **Sezioni secondarie chiuse.**

**Smartphone:** Quadratura sticky su una riga, elenco a due righe da 55 px, editor in bottom sheet con ‹ i/N › e azioni sticky in basso.

**Righe visibili** (misurate sulla demo e sul mockup alla stessa viewport; nessuna differenza fra chiaro e scuro):

| Viewport | Oggi | Proposta (tutte chiuse) | Proposta (1 aperta) |
|---|---|---|---|
| 1280×720 | 6 (0 al caricamento) | 15 | 10 |
| 1366×768 | 7 (0 al caricamento) | 16 | 12 |
| 1440×900 | 9 | 21 | 16 |
| 1920×1080 | 13 | 26 | 23 |
| 375×812 | 3 | 9 | 9 (editor nel bottom sheet) |

Oggi un articolo aperto occupa 483–676 px su desktop e 1068 px su smartphone. Nessuna dipendenza dal backend: la sincronizzazione usa `lineSources`, `fragments` e `selection`, che esistono già.

## 9. Task e dipendenze

| ID | Traccia | Contenuto | Dipende da | Proprietà file |
|---|---|---|---|---|
| G0 | Geometria | Verificare da dove arriva la ricompressione delle foto (PWA, galleria, condivisione); se dipende dall'app, conservare la risoluzione piena della fotocamera | — | `receipts/receipt-capture.*`, upload |
| G1 (EV-BOX1) | Geometria | Allineamento ordinato nel raffinatore, profilo per fascia con angolo locale, soglia di unicità, fixture sintetiche | — | `Extraction/ReceiptBoxRefiner.cs`, `ReceiptLayoutReader.cs` |
| G2 | Geometria | Tile tagliati nello spazio bianco e unione per sequenza | G1 (per l'unione) | `ReceiptExtractionBudget.cs`, `ReceiptExtractionTiles.cs` |
| G3 | Associazione | Sconti, note e dettagli quantità collegati all'articolo come evidenza visiva | — | `ReceiptReferenceAssembler.cs` (solo la parte evidenza), `ReceiptExtractionMapper.cs`, DTO di estrazione |
| G4 | Preprocessing A | ADR OpenCvSharp4 slim, `IReceiptGeometryAnalyzer`, derivato normalizzato, `PageGeometry` con migrazione, catena delle coordinate, toggle originale/normalizzato | decisione OpenCV; meglio dopo G0 e G1 | nuovo `Imaging/*`, storage, migrazione, tiling |
| G5 | Preprocessing B | Modello unico delle righe fisiche (quadrilateri) che alimenta il raffinatore | G1, G4 | `Imaging/*`, `ReceiptBoxRefiner.cs` |
| G6 | Preprocessing C | Dewarp | **rinviato**, solo se A+B non bastano | — |
| U1 | UI evidenze | Riquadri meno invasivi, stima resa diversa, nessun frammento non citato, legenda | — | `receipt-evidence.*`, `receipt-detail.css` |
| UXC-1…9 | UX | Revisione compatta (dettaglio in GEO-C) | — | `receipt-detail.*`, nuovi `receipt-lines.*`, `review-splitter.ts`, `receipts.css` |
| UXC-R | UX | Review UX, accessibilità e architettura | UXC-1…9 | — |

Collegamenti:
- **EV-TOT1** beneficia di G1/G5, cioè del rilevatore di colonne.
- **UX-CR1** (dashboard di revisione catalogo) resta separato.
- **CAT-N1** è indipendente.

## 10. Stime (effort AI-assistito)

| Blocco | Ore stimate | Modello / effort |
|---|---|---|
| G0 | 1–2 | Luna / medio |
| G1 | 8–12 | Sol / alto |
| G2 | 6–8 | Sol / alto |
| G3 | 3–4 | Sol / medio |
| G4 (ADR + fase A) | 16–23 | Sol / alto, review Astra |
| G5 (fase B) | 10–16 | Sol / alto |
| U1 | 3–4 | Terra / medio |
| UXC-1…9 + R | 38–52 (centrale 46) | Sol, Terra (mobile), Luna (sezioni, misure), Astra (review) |
| Review indipendenti e integrazione | 4–6 | Astra / alto |

- **Nucleo consigliato per primo:** G0+G1+G2+G3+U1 ≈ 21–30 h di effort.
- **Revisione compatta:** UXC ≈ 38–52 h.
- **Preprocessing:** A+B ≈ 26–39 h.

Le ore sono di **effort**, non di calendario. Lavorando in parallelo il tempo reale è più basso: su OR12 la stima era 3,5–4 h, il consuntivo circa 1 h 20 con 4 subagenti. Il consuntivo per task va registrato nella TASKBOARD.

## 11. Parallelizzazione con subagenti

- **Traccia backend geometria** (G1 → G2, più G3 in parallelo su file distinti): 2 subagenti Sol, ciascuno nel proprio worktree.
- **Traccia UX** (U1 + UXC), indipendente dal backend. Un solo subagente scrive su `receipt-detail.*`, per evitare conflitti: Sol per UXC-2…6 e U1 in sequenza, poi Terra per il mobile (UXC-7) e Luna per UXC-8/9.
- **G0** in parallelo, piccolo e indipendente.
- **G4** parte dopo l'approvazione dell'ADR, in parallelo a UXC; G5 dopo G1 e G4.
- **Review:**
  - Astra su G1/G2 (rischio di falsa verifica);
  - review di sicurezza su G4 (dipendenza nativa, decoder);
  - review UX e accessibilità su UXC.

## 12. Criteri di accettazione misurabili

**Geometria (G1–G3, U1)**, su fixture sintetiche e con replay offline delle diagnostiche già acquisite, senza nuove chiamate AI:
- Scontrino reale lungo: almeno il 95% delle righe lette con riquadro «Refined» entro 0,35 del passo dalla banda stampata; nessun disallineamento di riga nei tre casi segnalati.
- Righe fisiche contate entro ±2 dal conteggio visivo.
- Nessun articolo duplicato e nessun `TileMergeConflict` causato da strisce stimate.
- Riquadri rilevati direttamente da LFM mai modificati.
- Ogni sconto o nota stampata sotto un articolo evidenziato insieme all'articolo, nei due sensi.
- I casi ambigui restano «stimati», senza falsa precisione.
- Nessun conteggio economico cambiato senza ADR.
- Nessuna griglia: con scontrini lunghi si vede un solo riquadro pieno alla volta (selezionato o sotto il puntatore).
- Regressione: test mirati di assembler, estrazione, ledger e attestazione verdi.

**Preprocessing (G4)**:
- Originale e derivato attuale immutati (hash).
- Fallback con motivo quando un controllo fallisce.
- Round-trip delle coordinate sotto 0,5 px.
- Nessun crop dentro la carta, sui due campioni e sui casi sintetici (carta al bordo, fondo bianco, bordo mancante, rotazione di 90°).
- Angolo residuo centrale ≤1°.
- Al massimo 300 ms per pagina con thread fissati.
- Smoke reale senza perdita di righe né del totale.

**UX (UXC)**:
- A 1366×768: almeno 15 righe visibili al caricamento e almeno 10 con una aperta.
- A 1280×720: almeno 13 e almeno 8.
- A 1440×900: almeno 19.
- A 1920×1080: almeno 24.
- A 375×812: almeno 8, senza scroll orizzontale.
- Su desktop i pannelli scorrono in modo indipendente e Quadratura, Salva e Conferma restano sempre visibili.
- Sincronizzazione bidirezionale, filtro e scorciatoie funzionanti.
- Parità funzionale: attestazione, anomalie, pagamenti, dati, duplicato, conferma con e senza scostamento, azioni del ciclo di vita.
- Tema chiaro e scuro, accessibilità (nomi delle celle, `aria-current`, stato non solo a colore, bersagli ≥24 px).
- Lint, typecheck e build con exit code 0.

## Decisioni richieste al committente

1. **Libreria:** OpenCvSharp4 slim, con ADR (consigliato), oppure solo SkiaSharp. E se partire col preprocessing A subito o dopo il nucleo G0–G3, che è la raccomandazione.
2. **Sconti:** collegamento all'articolo solo visivo (consigliato) oppure anche nel ledger (ADR).
3. **UX:**
   - ordine delle righe: ordine dello scontrino con filtro «Da verificare» (consigliato) oppure righe da verificare in testa;
   - conferma: popover (consigliato) oppure pannello inline;
   - chiusura automatica della sidebar durante la revisione (facoltativa).
