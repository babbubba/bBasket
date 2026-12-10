# GEO-INT + chiusura G1/G2 — piano congiunto (2026-12-09)

Questo piano non autorizza nulla da solo: PR, merge, deploy e cancellazione di branch richiedono il consenso del committente (AGENTS.md, WORKFLOW).

- Autore: architetto indipendente (subagente). Non ha modificato il codice prodotto né i branch condivisi.
- Prove: sonde eseguite su due worktree staccati e temporanei.
  - WIP: `origin/dev` cc17bd2 + `git revert e75d517` + `git cherry-pick b43500a`.
  - Prototipo delle regole minime: `origin/dev` + una patch di sola sonda.
- Output, script e diff del prototipo: [`docs/reviews/20261209-GEO-INT-wip-probes/`](../reviews/20261209-GEO-INT-wip-probes/).
- Riferimenti: [review di integrità degli importi](../reviews/20261208-GEO-consolidated-amount-integrity.md), [review G1/G2](../reviews/20261207-GEO-G1-G2-integrity-review.md), [ri-verifica G4c](../reviews/20261208-GEO-G4c-security-reverification.md), [GEO-NEXT-PLAN](GEO-NEXT-PLAN.md), ADR-37.
- Obiettivo del committente: nessun `Verified` falso, nessuna riga persa in silenzio, nessun doppio conteggio. La quota di `Verified` **non** è un obiettivo: nel dubbio `Estimated`, `Conflict` o `Incomplete`.

## 1. Decisioni

1. **Il WIP G1/G2 (`b43500a`) non è la base.** Non va completato né unito, né in tutto né in parte come codice di prodotto. Motivi misurati al §3.
2. **R3, R1, S1, S2, S3 e F2b si chiudono con un unico intervento sul raffinatore attuale** (pacchetto PA). Non si aggiunge un allineatore: si aggiunge un "veto" fail-closed sulla promozione a `Refined`.
3. **R2 si chiude nella regola d'identità della sovrapposizione** (pacchetto PB). PB va unito **prima o insieme** a PA: il prototipo mostra che togliere `Refined` senza PB peggiora i duplicati sul derivato (§3.3).
4. **Restano separati, perché su componenti diverse:**
   - W1 (assemblatore, PC);
   - N1 e N2 insieme (normalizzatore, PD: stesso file, quindi un solo intervento);
   - la chiusura documentale di G1/G2 (PE).
5. **Confine geometria / integrità economica: il raffinatore decide solo con l'inchiostro e il conteggio delle righe, mai con il testo.**
   - Non usa importi, regex di quantità né parole. Gli indizi testuali del WIP (B2) sono esclusi per costruzione.
   - L'integrità economica resta in `ReceiptSpatialRules`, nel mapper, nell'assemblatore e nel ledger (§4).

## 2. Cause radice su `dev` (cc17bd2) e regola minima

### R3 — colonna descrizioni spostata di circa un passo, promossa a `Refined`

**Dove nasce.**
- `ReceiptBoxRefiner.cs:135-139`: le bande d'inchiostro sono cercate solo entro ±0,25 passo dai bordi della regione disegnata dal trascrittore. Le righe stampate appena fuori sono invisibili.
- `ReceiptBoxRefiner.cs:142` e `:196-203` (`SnapAll`): l'unico controllo è "tante bande quante righe, spostamento ≤ 0,5 passo". Non c'è un controllo di unicità: l'allineamento spostato di ±1 riga è altrettanto coerente.
- `ReceiptBoxRefiner.cs:156`: ne segue la qualità `Refined`.

**Dove fa danno.** `ReceiptSpatialRules.cs:25,58,68-78,140`: con `Refined` la tolleranza scende a 0,10. `SameRow` diventa vero con la riga vicina, e `Assess` restituisce `Verified` (riga 140). Lo stesso box sposta anche le righe visive del prompt dell'interprete (`VisualRows`), che quindi tende a citare proprio l'importo vicino.

**Regola minima: delimitazione.** Un gruppo multi-riga resta `Refined` solo se a entrambe le estremità delle righe agganciate c'è una di queste condizioni:
- carta bianca per più di 1,5 passi;
- il bordo dell'immagine, senza inchiostro tagliato;
- una riga occupata da un box non `Estimated` di colonne sovrapposte.

Una banda d'inchiostro adiacente e non occupata significa che l'intero gruppo può stare una riga più su o più giù: si torna al box originale `Estimated`.

**R3 sui box a riga singola** (JSON cloud, S3/E3, box spostato di 0,8–1 passo): la stessa regola va applicata alla **sequenza**. Si percorrono le righe stampate della colonna verso l'esterno finché c'è carta bianca. Ogni riga incontrata deve essere letta da qualche riga del layout, con il centro del box entro mezzo passo e colonne sovrapposte. Un'unica riga d'inchiostro non letta invalida tutta la sequenza.

### R1 / S1 — pagina inclinata, colonne raffinate in modo indipendente

**Dove nasce.**
- `ReceiptBoxRefiner.cs:116-118,134`: la maschera e le bande sono della sola colonna della regione. Ogni colonna è precisa localmente, ma nessuno misura l'inclinazione della pagina.
- `ReceiptSpatialRules.cs:68-78`: `SameRow` confronta solo intervalli verticali, senza il termine Δx·tanθ. A 3° e circa 380 px di distanza fra le colonne, la deriva è di 0,83 passi: DESC k+1 cade sulla riga di PRICE k.

**Regola minima: veto d'inclinazione.**
- Si stima l'inclinazione della pagina con un profilo di proiezione: ricerca dell'angolo fra −8° e 8° a passi di 0,1°, sulla maschera d'inchiostro dell'intera immagine sottocampionata a circa 800 px.
- Nessun `Refined` se `|tanθ| × larghezza dell'immagine > 0,25 passo`.
- Sulle pagine normalizzate (G4 `Applied`) l'inclinazione residua è circa 0, quindi la perdita è quasi solo sulle foto non normalizzabili.

**Da verificare in PA (A0).**
- Lo stesso meccanismo vale per i box `Detected`, che il raffinatore non tocca (`ReceiptLayoutReader.cs:74`). Nessuna sonda lo copre.
- Se una sonda inclinata con box `Detected` dà `Verified` falsi, PA porta la deriva della pagina nel layout e `SameRow` la usa come tolleranza aggiuntiva per coppie in colonne diverse (regola `spatial-v3`). Vedi la domanda Q2.

### R2 — riga della sovrapposizione contata due volte

**Dove nasce.** `ReceiptExtractionMapper.cs:190-198` (`AddFragments`). Due letture dello stesso testo in segmenti sovrapposti diventano un frammento solo se l'IoU è ≥ 0,8 (`:193-194`, `PositionOverlap` a `:535-546`).

Con 3–6 px di rumore fra le chiamate, oppure con un box raffinato in un segmento e stimato nell'altro, l'IoU scende sotto 0,8 e nasce un secondo frammento. `MarkIncomplete("UnresolvedOverlap")` scatta solo con un box nullo (`:198`), quindi il duplicato è silenzioso: lo intercetta solo il confronto col totale.

**Regola minima: identità per riga.**
- Se manca la coppia con IoU ≥ 0,8, una lettura con lo stesso testo e una sola candidata si fonde con quella candidata quando entrambe le condizioni valgono:
  - |Δy dei centri| è minore di metà dell'altezza minore;
  - la sovrapposizione orizzontale è ≥ 50 %.
- Con due o più candidate: `MarkIncomplete("UnresolvedOverlap")`, senza fusione.
- PB deve rendere la regola indipendente dalla qualità dei box. Deve inoltre verificare se i duplicati residui sul derivato nascono qui o nell'unione dei tile (`ReceiptTranscription.Merge` in `ReceiptExtractionTiles.cs`).

### W1, F2b, N1 (per completezza)

- **W1:** `ReceiptReferenceAssembler.cs:500-504`. Un segmento senza righe e senza rettifiche diventa `incomplete` + `ManualReviewRequired`, anche quando contiene solo il piè di pagina. Regola: resta completo solo se tutte queste condizioni valgono:
  - non è il primo segmento della pagina;
  - ha almeno un fatto di documento o un pagamento accettato;
  - nessun importo stampato resta scoperto (il controllo di copertura per token esiste già, `:506-520`).
- **F2b:** `ReceiptBoxRefiner.cs:118,128`: il passo deriva dall'altezza del box, senza limite rispetto all'immagine. `:246-259`: lo smoothing costa O(altezza × raggio), con raggio = passo/14. Regola: rifiutare un passo maggiore di `height/2` e limitare il raggio; test con box di altezza 10⁶ sotto 1 s.
- **N1:** `ReceiptPageNormalizer.cs:107`. Il `catch` generico fa ricadere sul derivato anche per errori transitori. Regola: ricadere solo sugli esiti relativi ai dati e lasciare propagare `DbException`, `NpgsqlException`, `TimeoutException` e gli errori di storage transitori.

## 3. Evidenze delle sonde (nessuna AI, nessuna foto reale)

### 3.1 Casi registrati (`RecordedCasesProbe`, 36 test, incluso E7c)

| Caso | dev (dagli output salvati) | WIP (revert + cherry-pick) | Prototipo PA (inclinazione + delimitazione multi-riga) | Prototipo PA + regola di sequenza per le righe singole |
|---|---|---|---|---|
| E7c ±0,8–1,1 (R3) | 8 `Verified` falsi per spostamento | **0** | **0** | **0** |
| E10 2,5°, 3°, −3° (S1/R1) | 9 `Verified` falsi per angolo | 0 | 0 | 0 |
| E10 1° (legittimo) | 10 `Verified` corretti | **0** (perdita) | **0** (perdita) | **0** (perdita) |
| E2 ±1,1, E4, E4b (S2/S3) | `Refined` sulla riga sbagliata | `Estimated` | `Estimated` | `Estimated` |
| E3 0,8/1,0 (box singolo spostato) | `Refined` sbagliato | `Estimated` | **`Refined` sbagliato (S3 aperto)** | `Estimated` |
| `Refined` corretti residui | E3 0,2 | E8, E8b, E2b modi 0/2, E1b/E6 righe 0–1 | E3 0,2 | E3 0,2 |
| E5 (righe identiche nella sovrapposizione) | 6 righe | **5 righe, una persa in silenzio (B4)** | 6 | 6 |
| E5b | 6, nessun conflitto | **5 + `TileReadDisagreement` falso (B4)** | 6 | 6 |
| E5d (stessa cella letta in due modi) | 1 riga con conflitto | **2 righe `Single`, duplicato (S4)** | 1 con conflitto | 1 con conflitto |
| F2b | 3 input oltre 10 s | 0 lenti | non eseguito | non eseguito |

Output:
- `out-recorded-wip.txt`, `out-recorded-rule*.txt`;
- riassunti `summary-recorded-*.txt`;
- confronto con `../20261208-GEO-integrity-probes/out-recorded-baseline.txt`.

### 3.2 Matrice differenziale (`GeoProbeTests`, 60 casi, pagina normalizzata e derivato forzato)

Totali sulle 60 ricevute, da `compare-geo.txt` (FV = righe `Verified` false; dup = righe duplicate):

| Albero / variante | Normalizzata: V, FV, dup | Derivato: V, FV, dup |
|---|---|---|
| dev (candidato 2230e62, salvato) | 1349, **2**, 7 | 1051, **4**, 25 |
| WIP | 484, 0, 11 | 484, 0, 10 |
| Prototipo: solo veto d'inclinazione | 1289 (−4,4 %), 0, 7 | 745 (−29 %), 0, 35 |
| Prototipo: inclinazione + delimitazione multi-riga + R2 | 1284 (−4,8 %), 0, **2** | 730 (−30,5 %), 0, **16** |
| Idem + regola di sequenza per le righe singole | 725 (−46 %), 0, 2 | 608 (−42 %), 0, 16 |

Lettura:
- **Tutte le varianti del prototipo e il WIP portano i `Verified` falsi a 0**: chiudono R1 e R3 sulla matrice.
- **Il WIP costa di più e peggiora l'integrità.**
  - Toglie tutti i `Verified` dei layout a celle separate (H2), anche su pagina dritta: S-H2-a0 passa da 12 a 0.
  - Introduce un duplicato segnalato su pagina normalizzata dove dev non ne aveva (L-H2-a-3, L-H2-a2,5, L-H2-jit*, L-H2-key0.08-a1).
  - Reintroduce B4 e S4 nell'unione dei tile.
  - Ha 8 test che falliscono (sotto) e circa 1400 righe mai riviste.
- **La regola di sequenza per le righe singole, nel prototipo ingenuo, è fragile.** L'inchiostro non testuale (bordo della carta in cima alla pagina: y=9 sul normalizzato, y=129 sul derivato) invalida per cascata intere ricevute (diagnosi in `diag.txt`, solo nello scratchpad). PA deve escludere bordi, loghi e QR prima di contare una riga "non letta", ad esempio con `ReceiptRowDetector`, già su dev, e il suo modello di bande scartate. La perdita reale dopo questa correzione non è misurata.
- **Senza PB, togliere `Refined` peggiora il derivato inclinato con rumore.**
  - L-H2-jit5-a2,5: dovuto 340,10 contro 326,20, 4 duplicati;
  - L-H2-jit3-a-3: 24 righe con importo sbagliato o mancante, dovuto 130,29.
  - Entrambi segnalati (NeedsReview, incompleti), ma peggiori di dev. È il motivo per unire PB prima o insieme a PA, con criterio "nessun caso peggiore di dev" su dup/lost/wrong/dovuto.
- **W1 resta presente in tutte le varianti**: L-*-a0 normalizzati, NeedsReview/incompleti.

### 3.3 Test del WIP

`dotnet test` sui filtri Extraction, Imaging, ReceiptBoxRefiner, ReceiptSpatial e ReceiptTranscription, con PostgreSQL: **8 falliti su 616**. Sono gli 8 noti:
- 5 in `ReceiptRowAlignmentTests`;
- 1 in `ReceiptBoxRefinerTests`;
- 2 `AmountMatrix` `NULLAMT` (desc/both). Il recupero dell'importo dalla riga visiva non avviene più, e l'evento viene segnalato: è fail-closed, ma il test codifica il vecchio `Verified`.

Lo stesso filtro sul prototipo PA dà **542/542 superati**, in entrambe le varianti: i test esistenti non discriminano le nuove regole (S7). Servono i test permanenti del pacchetto P0.

## 4. Confine fra geometria, integrità economica e pubblicabilità

| Livello | Responsabilità | Codice | Non deve |
|---|---|---|---|
| Geometria (precisione) | Il box racchiude un'unica banda d'inchiostro della sua colonna | `ReceiptBoxRefiner` (bande, aggancio) | — |
| Geometria (identità di riga) | Assegnamento unico: sequenza delimitata, un solo proprietario per riga stampata, deriva della pagina ≤ 0,25 passo. Solo allora `Refined` | `ReceiptBoxRefiner` (veto PA) | usare testo, importi, regex, ruoli |
| Integrità economica: associazione | `Verified` / `Conflict` / `Unverified` dalla sola geometria versionata e dalla qualità dei box | `ReceiptSpatialRules` (`spatial-v2`; `spatial-v3` solo se A0 lo dimostra) | fidarsi di `Refined` oltre la sua tolleranza; vedere la pubblicazione |
| Integrità economica: identità e copertura | Un frammento per riga stampata fra segmenti e tile; duplicati dubbi → `Incomplete`; copertura per segmento | mapper (`AddFragments`), `ReceiptTranscription.Merge`, assemblatore | dipendere dalla qualità dei box per l'identità |
| Integrità economica: quadratura | Dovuto, totale dichiarato, doppio conteggio | `ReceiptLedger` (dominio, invariato) | — |
| Pubblicabilità (altro analista) | Pubblicare solo `Verified` + `Reconciled` + copertura completa | fuori da questo piano | leggere `BoxQuality` direttamente |

Regole di confine:
- `Refined` vuol dire "precisione **e** identità di riga dimostrate"; tutto il resto è `Estimated`. Non serve un nuovo valore enum: il contratto (`BoxQuality` nelle evidenze) resta invariato.
- PA aggiunge un tag di versione del raffinatore (ad esempio `refine-v2`) nella provenienza delle evidenze, così le revisioni sono distinguibili (ADR-36).
- Il motivo del veto (`tilt`, `undelimited`, `contested`, `unread-row`) va nella diagnostica, non nel percorso economico.

## 5. Pacchetti

Vincoli:
- al massimo 2 agenti che compilano in parallelo;
- ownership esclusiva dei file;
- un solo intervento per componente;
- PR piccole verso `dev`, una alla volta;
- branch `fix/*` o `feature/*` da uno SHA noto di `dev`.

| ID | Scopo | File posseduti (esclusivi) | Dipende da | Modello / effort suggeriti |
|---|---|---|---|---|
| P0 | Test di regressione permanenti dalle sonde (già in corso) | `feature/geo-int-tests`: nuovi file di test sotto `tests/.../IntegrityProbe` o `Extraction/Integrity*` | — | in corso |
| PA | Veto del raffinatore: R3, R1/S1, S2, S3, F2b, tag di versione | `src/.../Extraction/ReceiptBoxRefiner.cs`, `tests/.../ReceiptBoxRefinerTests.cs`, nuovo `tests/.../Extraction/RefinerVetoTests.cs`. Solo se A0 lo dimostra: `ReceiptSpatialRules.cs`, `AiTypes.cs` (campo di deriva) | P0 unito (per sbloccare i test) | Sol high; review Astra |
| PB | Identità della sovrapposizione: R2, robusta a box non raffinati | `ReceiptExtractionMapper.cs` (`AddFragments`, `PositionOverlap`, `NearSame`); `ReceiptExtractionTiles.cs` solo se la diagnosi indica `Merge`; nuovo `tests/.../Extraction/OverlapIdentityTests.cs` | P0 | Sol high |
| PC | W1: segmento di solo piè di pagina | `ReceiptReferenceAssembler.cs` (righe 500-504), nuovo test | P0 | Luna o Sol medium |
| PD | N1 + N2 (stesso file) | `Imaging/ReceiptPageNormalizer.cs`, `Imaging/NormalizedPageRows.cs` (o il chiamante del rilevatore), test di flusso del normalizzatore | — | Sol medium |
| PE | Chiusura documentale G1/G2 | ADR-37 §10 (N5: invariante `tiles(w,h,MaxAspect·P/w) ≤ tiles(P,h,MaxAspect)`), [GEO-NEXT-PLAN](GEO-NEXT-PLAN.md) §2, commento di `ReceiptExtractorStage.cs:66-71` (N5), TASKBOARD | dopo Q1 | Coordinatore |
| PF | Review di integrità indipendente di PA + PB insieme | sola lettura; sonde in un worktree proprio | PA, PB | Astra high |

### Test discriminanti e criteri di accettazione

**PA**
- E7c ±0,8/1,0/1,1/−1,1: 0 `Verified`, nessun `Refined` su riga sbagliata.
- E10 2°/2,5°/3°/−3°: 0 `Verified` falsi.
- E2, E3 (0,6–1,0), E4, E4b: nessun `Refined` sbagliato.
- F2b: altezza 10⁶ sotto 1 s.
- A0: nuova sonda inclinata con box `Detected` in due colonne; decide `spatial-v3`.
- Ogni test deve **fallire su dev cc17bd2** e passare dopo la correzione.
- Sulla matrice da 60 casi: 0 FV su entrambi gli spazi, 0 `Refined` sbagliati.
- Nessun caso peggiore di dev su lost, dup, wrong e dovuto, **misurato insieme a PB**.
- La perdita di `Verified` va riportata per caso, senza soglia minima: non è un obiettivo.
- Le righe singole escludono l'inchiostro non testuale (bordo carta, logo, QR); test sintetico con bordo della carta nell'immagine.

**PB**
- TL-H0-jit3 ±; L-H0-jit3/5 sul derivato; L-H2-jit3/5 sul derivato con PA attivo: 0 duplicati silenziosi.
- Un dubbio dà `UnresolvedOverlap` + `Incomplete`.
- Righe identiche adiacenti (E5 trasposto a segmenti): nessuna riga persa.
- Dovuto mai superiore a quello di dev a parità di input.
- Retry (`RetrySettingChangeProbe`): invariato.

**PC**
- L-H2-a0 / L-H0-a0 normalizzati (6 casi W1): Reconciled e completi.
- Segmento intermedio senza righe ma con importi scoperti: resta incompleto (test che deve fallire con la regola troppo larga).

**PD**
- N1: database irraggiungibile durante `ResolvePinnedAsync` → eccezione propagata, tentativo ripetuto sullo stesso pin, nessun `CheckpointMismatch`. Riga assente → ricaduta sul derivato come oggi.
- N2: rilevatore sotto il gate o con limite di pixel; caso rumoroso 2400² misurato in Release.

**PF**
- Ripetere le sonde 3.1 e 3.2 su `dev` dopo PA e PB.
- Criteri di [GEO-NEXT-PLAN §2](GEO-NEXT-PLAN.md), con questa eccezione: "E1–E10 discriminano su 201b5f6" diventa "discriminano su cc17bd2".

Per tutti: suite completa con PostgreSQL e smoke Compose verdi, condizione necessaria e non sufficiente. Vincolo di costo di ADR-37 §10 invariato: nessun pacchetto tocca il piano dei tile.

### Ordine e parallelismo

1. **Ondata 1 (adesso):** P0, in corso, + PA (sviluppo). PD può partire al posto di PA se P0 sta ancora compilando e si vuole restare a 2 compilazioni.
2. **PR 1: P0.** Test permanenti, con i casi R1/R2/R3/W1 marcati come difetti noti (skip con ID del pacchetto).
3. **Ondata 2:** PB + PA (rebase su `dev` dopo P0). File disgiunti, quindi niente conflitti.
4. **PR 2: PB** (togliere lo skip dei casi R2).
5. **PR 3: PA**, solo dopo che le misure combinate PA+PB sono "nessun caso peggiore di dev" (togliere lo skip dei casi R1/R3).
6. **PF:** review indipendente di `dev` con PA e PB. È il gate prima di affidarsi alla pubblicazione automatica dei prezzi.
7. **Ondata 3:** PC + PD in parallelo (file disgiunti). **PR 4: PC**, **PR 5: PD**.
8. **PE:** documentale, nessuna compilazione, in qualunque momento dopo Q1.

## 6. Destino del WIP G1/G2 e dei rilievi della review 2026-12-07

| Rilievo | Stato con questo piano |
|---|---|
| B1, B2, B3 | Appartengono all'allineatore ordinato del WIP: con il WIP scartato non si applicano. Le sonde E1–E8, E2b ed E7a/b restano come test permanenti (P0) contro una reintroduzione. |
| B4, S4 | Appartengono all'unione per sequenza di G2: scartata. L'unione di `dev` passa E5/E5b/E5d (prova salvata). |
| S1, S2, S3 | Chiusi da PA (veto d'inclinazione, delimitazione, sequenza per le righe singole). |
| S5 (rilevatore) | Rilevante solo se PA usa `ReceiptRowDetector` per escludere l'inchiostro non testuale. In quel caso il miglioramento del rilevatore del WIP (+169 righe) può essere riportato **dentro PA**, con i suoi test ripristinati e corretti (`Detector_finds_uniform_rows…`, `A_QR_like_block…`). |
| S6 (tagli dei tile) | Non si introducono tagli posizionati: nessun difetto d'integrità misurato li richiede. |
| S7 | Coperto da P0 e dai criteri "deve fallire su cc17bd2". |
| 8 test falliti del WIP | Si scartano con il codice a cui appartengono. `NULLAMT` va aggiornato solo se PA ne cambia l'esito (il prototipo no). |
| `ReceiptRefinerAdversarialTests.cs` (WIP, 469 righe) | Da recuperare come sorgente di casi per P0/PA, non come codice. |

## 7. Rischi e non provato

- Frequenza reale con cui un modello disegna una colonna fuori di circa un passo: sconosciuta. Le sonde dimostrano solo il comportamento del codice.
- Perdita reale di `Verified` con la regola di sequenza per le righe singole corretta per l'inchiostro non testuale: non misurata.
- R1 con box `Detected`: non sondato (A0).
- Rielaborazione della stessa ricevuta con due job distinti dopo un cambio di normalizzazione: non provata (eredità della review 2026-12-08).
- Il prototipo è solo una sonda: `diff` in `prototype-rule.diff.txt` (variabili d'ambiente `PROBE_*`). Non va copiato nel prodotto così com'è.

## 8. Domande che richiedono il committente

- **Q1.** Abbandonare come obiettivo di prodotto l'allineatore ordinato G1 e l'unione per sequenza con tagli G2 (WIP `b43500a`), sostituiti dal veto PA. Inoltre: archiviare o cancellare il branch remoto `feature/geo-rows-fix`. La cancellazione richiede l'autorizzazione esplicita.
- **Q2.** Se A0 dimostra R1 anche con box `Detected`, PA modifica la regola versionata `ReceiptSpatialRules` (`spatial-v3`, tolleranza per la deriva fra colonne) nella stessa PR. È una modifica di una regola d'integrità versionata (ADR-36): serve conferma che rientri nel mandato senza un nuovo ADR, oppure una nota ADR.
- **Q3.** Autorizzazione per le PR 1–5 verso `dev`, una alla volta, nell'ordine del §5.

**Risposte (2026-12-10).** Q1: il committente conferma di non completare il WIP G1/G2; il branch resta, senza cancellazioni. Q2 e Q3: rientrano nell'esecuzione autonoma richiesta il 2026-12-09 (nota ADR se serve `spatial-v3`; PR verso `dev`, mai `main`).
