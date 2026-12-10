# Review indipendente — correzioni di integrità degli importi GEO-INT (PB + PA)

- Data: 2026-12-10. Revisore: subagente indipendente (claude-opus-5-5). Non ha scritto il codice rivisto.
- Oggetto: `git diff origin/dev...HEAD` su `feature/geo-int-refiner`, HEAD 3ca50b8 (PB R2, PA refine-v2 + `tilt-detected`, merge di `origin/dev` fc74672). Base di confronto: `origin/dev` fc74672.
- Metodo: sonde differenziali usa e getta, stesso sorgente compilato su due worktree temporanei (`origin/dev` e HEAD), mai committate. Pipeline reale (`GeoPipeline`: analizzatore, piano dei tile, merge, assembler, mapper su PostgreSQL usa e getta, ledger di dominio); trascrittore finto e interprete oracolo. Nessuna chiamata AI, nessuna foto reale.
- Obiettivo del committente: nessun `Verified` falso, nessuna riga persa in silenzio, nessun doppio conteggio. Il tasso di `Verified` non è un obiettivo. Vincolo del mandato: rispetto a `origin/dev` niente deve peggiorare.

## Verdetto

**REQUEST CHANGES.**

- **Cosa funziona.** Su tutte le sonde di pipeline, 488 esecuzioni oltre la matrice dell'autore, HEAD ha **0 `Verified` falsi**, contro 20 su `dev`. Il veto chiude R1 sull'inclinazione globale e R3/S2/S3 nei casi del piano. Le pagine dritte e normalizzate della matrice restano invariate. I test tolti da Skip sono discriminanti.
- **Cosa blocca: M1.** Fuori dalla matrice dell'autore (rumore fra le chiamate ≥ 8 px, colonna prezzi spostata di un passo intero, righe identiche ripetute), HEAD **introduce doppi conteggi e perdite di righe dove `dev` non li aveva**, con l'importo dovuto oltre il totale stampato. Sono tutti segnalati: `UnresolvedOverlap`, copertura incompleta, `NeedsReview`, importi `Unverified`. Violano però il criterio del piano §5 («nessun caso peggiore di dev su dup/lost/dovuto») e il vincolo del mandato.
- **Da correggere insieme: M2.** È un buco piccolo nella regola di sequenza: R3/S3 resta aperto quando la riga lasciata libera è tagliata dal bordo del tile. Esiste anche su `dev`.
- Gli altri rilievi sono residui preesistenti o minori.
- Se il committente accetta regressioni segnalate in cambio dell'azzeramento dei `Verified` falsi, il verdetto diventa APPROVE WITH RESIDUALS. In quel caso M1 e M2 vanno chiusi prima di togliere la sospensione della pubblicazione (PR #4).

## Rilievi

Severità: ALTA = viola un invariante economico; MEDIA = viola un invariante in casi plausibili ma segnalati, oppure lascia aperto un difetto dichiarato chiuso; BASSA = costo, copertura dei test, prestazioni.

### M1 — MEDIA-ALTA, introdotto: doppio conteggio e righe perse sul derivato con rumore ≥ 8 px

**Riproduzione minima.** Aggiungere in `GeoMatrixIntegrityTests.Cases` il caso seguente ed eseguirlo in `Overlap_row_read_by_two_segments_is_counted_once` con `GeoSpace.Derivative, Derivative`:

```
["L-H2-jit8-a2.5"] = new(40, Long(2.5), "H2", Jitter: 8)
```

| Albero | Righe | Doppi conteggi | Dovuto | Note |
|---|---|---|---|---|
| `dev` | 41/40 | 0 | 326,20 (= vero) | 1 duplicato segnalato; `AssertIntegrity` passa |
| HEAD | 44/40 | A34, A35, A36 (×2, `Unverified`) | **366,79** | `UnresolvedOverlap`, `NeedsReview` |

Su HEAD il test fallisce su `DoubleCounted`.

**Altri casi peggiori di `dev`** (output delle sonde, sezione «Sonde» sotto):
- Righe identiche ripetute (`BIRRA CHIARA 33CL` ×2/×3/×7 a 1,25), H2, rumore 8 px, 2,5°, derivato: doppi conteggi 0 → 1–2, dovuto oltre il vero (es. `rep33x2-760-H2-jit8`: 302,01 → 318,41).
- `L-H2-NEIGH` con la colonna prezzi disegnata un passo intero fuori (`PriceShift ±1,667`), 0° e 1,5°: doppio conteggio 0 → 1, dovuto 338,20 contro 326,20. Su `dev` lo stesso caso aveva però 1 `Verified` falso: è uno scambio.
- `TL-H0-jit8/12-a2.5` e le righe ripetute H0 con rumore 8 px: una riga persa in più rispetto a `dev` (A04), senza anomalia che la nomini; solo la copertura del segmento è incompleta.

**Causa.** Su `dev` le letture della sovrapposizione erano agganciate alla stessa banda d'inchiostro (`Refined`), quindi l'IoU era ≥ 0,8 anche con rumore. Con il veto restano i box `Estimated` del trascrittore, distanti 16 px fra loro (oltre metà dell'altezza di 18 px). Così `MatchOverlap` non trova candidati sulla stessa riga. La registrazione non parte: richiede almeno 3 abbinamenti del primo passaggio, che mancano proprio quando lo sfasamento supera metà dell'altezza.

**Correzione suggerita.** Avviare la registrazione anche dalle coppie a testo **univoco**: una sola lettura con quel testo nel segmento e una sola nei segmenti precedenti, entro un passo. L'identità di queste coppie non dipende dalla posizione. In alternativa, usare per l'identità di sovrapposizione il box agganciato anche quando la promozione è respinta: il veto riguarda l'identità di riga fra colonne, non la precisione verticale dell'inchiostro. In entrambi i casi:
- aggiungere `L-H2-jit8-a2.5` ed `L-H0-jit8-a2.5` (derivato) ai casi permanenti;
- aggiungere un caso con righe identiche ripetute nella sovrapposizione fra segmenti: oggi le coprono solo i test di merge dei tile.

### M2 — MEDIA, preesistente, R3/S3 non chiuso: riga lasciata libera tagliata dal bordo dell'immagine

**Dove.** `RefinerVetoRule.Walk`, `if (!multi && Cut(row)) { delimited = true; break; }`.

**Meccanismo.** Una sequenza di box a riga singola che termina su una riga tagliata dal bordo è considerata delimitata, anche se quella riga è proprio la riga lasciata libera da una colonna spostata di un passo.

**Riproduzione (livello raffinatore).** `IntegrityPage.Uniform(38, firstCenter: 4)` su 800×900: la prima riga è tagliata dal bordo superiore.
- Descrizioni: celle `Estimated` esatte.
- Prezzi: celle `Estimated` x 596–684, tutte spostate di +24 px (un passo), compresa quella della riga tagliata.
- Poi `ReceiptBoxRefiner.Refine` e `ReceiptSpatialRules.Assess` come in `AssertNoForeignVerified`.

Esiti:
- `dev` e HEAD: 37 prezzi `Refined` sulla riga sbagliata, **37 `Verified` falsi**.
- Stesso input senza riga tagliata: HEAD 0, `dev` 32.
- Stesso risultato con descrizioni `Detected`, e con spostamento −1 passo quando è tagliata la riga in fondo.

Nel merge di due tile, sonda `edge first2/first5 shift+1`: 39–40 `Verified` falsi nel layout unito. L'unione è però `Incomplete` con 3 `TileEconomicDisagreement`, perché il tile superiore legge bene la sovrapposizione: quindi è segnalato. Su un segmento senza tile, o sul primo tile del segmento, non c'è un secondo lettore che lo segnali.

**Correzione suggerita.** L'esenzione `Cut` vale solo se la riga tagliata non è reclamata da nessuna riga del layout, in nessuna colonna (il trascrittore non l'ha letta). Se un'altra colonna la legge, la riga è stata letta e la colonna in esame l'ha lasciata scoperta, quindi va trattata come `unread-row`. Aggiungere un test permanente con riga tagliata letta e colonna prezzi spostata di ±1 passo.

### R-B — MEDIA, preesistente: pendenza locale con mediana ≈ 0 (carta incurvata o prospettiva a ventaglio)

Il veto `tilt` e `tilt-detected` usa solo `model.AngleDegrees`, la mediana degli angoli di riga. `rows-v1` misura anche l'angolo di ogni riga.

**Riproduzione (livello raffinatore).** `Uniform(11)`, ogni riga ruotata attorno al proprio centro: righe 0–3 a +3°, 4–6 a 0°, 7–10 a −3° (mediana −0,02°, angoli di riga misurati da +2,83 a −2,98).

| Box | `Verified` falsi su `dev` | `Verified` falsi su HEAD |
|---|---|---|
| Celle `Detected` | 6 | **6** |
| Celle `Estimated` raffinate | 6 | **6** |
| Blocchi `Estimated` a ±2° | 2 | **2** |

Simile con un ventaglio da +3° a −3° (2–4) e con curvatura in cima a 3–4° (3).

Nella pipeline completa le stesse deformazioni (ventaglio prospettico 3–10 %, curvatura parabolica) danno 0 `Verified` falsi su HEAD: ogni tile vede una parte della ricevuta con pendenza di segno costante, quindi la mediana del tile la rileva. Il buco resta per un tile che contiene sia la parte alta sia la parte bassa di una carta incurvata.

**Correzione suggerita.** Usare il massimo di `|row.AngleDegrees|` fra le righe misurate (o fra quelle nel tratto del candidato) al posto della mediana. È coerente con la regola: deriva ≤ ¼ di passo su ogni riga.

### R-D — MEDIA, preesistente, fuori dal diff ma nel perimetro R2: righe identiche nel merge dei tile con un tile spostato in blocco

**Riproduzione.** Caso E5 (6 righe `ACQUA 0,50` nella sovrapposizione fra due tile) con tutto il tile inferiore spostato.

| Spostamento | Righe | Segnalato |
|---|---|---|
| ≥ +12 px (metà dell'altezza del box) | 7/6 (14/12 con celle separate) | no: `Incomplete=false`, nessun conflitto (**doppio conteggio silenzioso**) |
| −24 px | 5/6 | no (**riga persa in silenzio**) |

Identico su `dev` e HEAD, per box `Estimated`, `Refined` e `Detected`.

**Proposta.** Quando due tile leggono nella sovrapposizione un numero diverso di righe con lo stesso testo, oppure le stesse righe non si abbinano uno a uno nello stesso posto, l'unione va segnata come incompleta: la stessa idea della banda condivisa del mapper.

### Rilievi BASSI

- **B1 — Righe corte, angolo misurato 0°.** Due righe corte su pagina inclinata di 3° con box `Detected` (`few2s-a3`): `rows-v1` misura le righe ma riporta angolo 0°. I box restano `Detected` e c'è 1 `Verified` falso, identico a `dev`. Il caso `unmeasured` vero (nessuna riga misurata) non è stato raggiunto da nessuna sonda: anche una sola riga viene misurata. Vedi la valutazione al punto 3.
- **B2 — Costo.** `Refine` ora decodifica l'immagine ed esegue `ReceiptRowDetector` anche per i layout nativi con soli box `Detected`, prima ritornava subito. Il veto aggiunge cicli ripetuti, ciascuno O(candidati × righe × linee).

  | Immagine | `dev` | HEAD |
  |---|---|---|
  | 1600×2400 | 0,05–0,06 s | 1,1 s |
  | 2400×2400 | 0,07 s | 1,4–1,6 s |
  | 3000×6000 (ridotta a 2400 di lato) | 0,4 s | 1,4–1,7 s |
  | Layout di soli `Detected` | 0 s | 0,6–0,86 s |

  È limitato e senza esplosione, ma si paga per ogni tile.
- **B3 — Correzione `SharedColumn` senza test permanente** (già dichiarato dall'autore). Il test `Tile_merge_keeps_every_row_when_tall_boxes_reach_the_neighbour_rows` copre `SideBySide`, non il requisito `other.Keep && SharedColumn` della regola sulle letture scartate.
- **B4 — Perdite fail-closed.**
  - `Reconciled` → `NeedsReview` senza difetti economici su `L-H2-jit5-a1/a1.5` derivato e sulle righe identiche H0 a 0 px di rumore (derivato, 2,5°): copertura incompleta per un dubbio di sovrapposizione.
  - Sulle pagine normalizzate con prospettiva residua i `Verified` scendono: ventaglio 3–6 % sulla ricevuta lunga, 40 → 18/22.
  - Sono coerenti con l'obiettivo e vanno solo conosciute. Il testo ADR «pagine dritte e normalizzate invariate» vale per la matrice differenziale, non in generale.

## Punti richiesti dal mandato

### 1. Ricerca di controesempi

Totali delle sonde di pipeline.

| Insieme | Esecuzioni | `Verified` (`dev` → HEAD) | `Verified` falsi (`dev` → HEAD) | Doppi conteggi (`dev` → HEAD) | Righe perse (`dev` → HEAD) |
|---|---|---|---|---|---|
| Matrice estesa | 84 casi × 2 spazi | 2955 → 2590 | **14 → 0** | 91 → 71 | 48 → 27 |
| Deformazioni e righe ripetute | 160 casi × 2 spazi | 9638 → 7509 | **6 → 0** | 101 → 97 | 146 → 120 |

La matrice estesa copre:
- inclinazioni intermedie 0,5/1/1,5/2/−2°;
- rumore 3/5/8/12/20 px;
- `PriceShift` ±0,8 e ±1 passo;
- `NEIGH`;
- distorsione trapezoidale 0,15;
- ricevute corte, lunghe e ravvicinate.

Le deformazioni sono il ventaglio prospettico e la curvatura parabolica. Le righe ripetute sono identiche, con lo stesso prezzo, nella sovrapposizione fra segmenti, con rumore 0–30 px.

Peggioramenti rispetto a `dev`:
- quelli di M1 (DC/LOST/dovuto, sempre segnalati);
- le perdite di `Reconciled` di B4.

Nessun caso peggiora sui `Verified` falsi. A livello di raffinatore:
- inclinazione globale (`Detected`, celle, blocchi): HEAD 0 `Verified` falsi da 0 a 6°, `dev` 9 da 2,5° in su;
- pendenza locale: R-B;
- riga tagliata dal bordo: M2;
- merge con righe identiche: R-D.

### 2. Regole speciali, soglie, test tolti da Skip

- Nessuna regola per insegna, modello o fixture nel diff; nessun uso di testo, importi o ruoli nel veto.
- Le costanti vengono dal piano §2: ¼ di passo, 1,5 passi, ½ passo, almeno 3 abbinamenti, ¼ dell'altezza.
- Le altre soglie sono generiche e non tarate sui casi della matrice:
  - inchiostro ≥ max(4; 0,15·glifo²);
  - riga tagliata entro 2 px dal bordo;
  - inchiostro tagliato ≥ max(3; 2 % della colonna).
- Test tolti da Skip: i file `GeoMatrixIntegrityTests`, `RecordedCasesIntegrityTests` e `IntegrityDefects` di HEAD, eseguiti sul codice di `dev`, danno **26 falliti / 46 superati / 2 ignorati (W1)**. Sono discriminanti.
- `RefinerVetoTests` e `OverlapIdentityTests` usano API nuove e non compilano su `dev`. I loro casi principali corrispondono alle sonde sopra: A0 a 2,5° e 3° dà 9 `Verified` falsi su `dev`.
- Su HEAD i filtri mirati danno 147 superati e 0 falliti (dettaglio in «Comandi»).

### 3. Declassamento `Detected` invece di `spatial-v3`, caso `unmeasured`

**Confermo la scelta (ADR-36).**
- È fail-closed e non cambia la regola versionata `spatial-v2`.
- Usa la stessa misura del veto ed è tracciata (`tilt-detected` nella diagnostica, `Refiner = refine-v2` nella provenienza del segmento).
- Effetto: con box `Estimated` `SameRow` non è mai vero, quindi le celle separate (H2) non sono più `Verified` su pagine inclinate oltre circa 0,45° (800 px di larghezza, passo 24). Le righe intere (H0, importo nella stessa riga) restano `Verified`.
- Una `spatial-v3` con deriva per riga recupererebbe `Verified`, ma richiede l'angolo nell'evidenza e una nuova versione della regola. Non serve all'obiettivo.
- Limite: la misura è la mediana del tile (vedi R-B).

**Caso `unmeasured`.**
- Se `rows-v1` non misura righe, i gruppi raffinati sono respinti (corretto) e i box `Detected` restano tali, come su `dev`. Non è un peggioramento.
- Le sonde non hanno raggiunto un vero `unmeasured`. Hanno trovato invece B1: righe misurate con angolo 0° falso.
- Suggerimento non bloccante: declassare i `Detected` anche quando il modello non può dare un angolo affidabile (meno di N righe di larghezza sufficiente, o righe a confidenza 0), coerentemente con il fail-closed dei gruppi.

### 4. Tempi, limiti, diagnostica, dati

- F2b: i 3 casi con altezza 10⁶ passano. Il limite «passo > metà immagine» e il raggio limitato bastano.
- Tempi: vedi B2.
- Diagnostica: `RefinerVeto` contiene solo indici, motivo, deriva e passo; nessun testo. Nessun nuovo log nel diff.
- Diff (15 file): nessun segreto, endpoint, IP, host privato, foto reale o nome d'insegna. Le occorrenze di «.Local» sono `DbSet.Local`.
- Provenienza: il campo `Refiner` è additivo e omesso se nullo.

## Sonde

Le sonde sono usa e getta e non sono committate. Sorgenti e output erano nello scratchpad della sessione: `ReviewProbe.cs`, `ReviewProbe2.cs` e i TSV `out-dev/` e `out-head/`. Si ricostruiscono dai parametri dei rilievi:
- la pipeline è una copia di `GeoPipeline` con ricevuta e proiezione parametrizzabili;
- le pagine sono quelle di `IntegrityPage`;
- il merge è quello dei casi E5.

## Comandi (exit code)

| Comando | Albero | Exit | Esito |
|---|---|---|---|
| `dotnet test tests/bBasket.Api.Tests -c Release --filter "…Integrity.GeoMatrixIntegrityTests\|…Integrity.RecordedCasesIntegrityTests"` con i test di HEAD | `origin/dev` fc74672 | 1 | 26 falliti, 46 superati, 2 ignorati (discriminanti) |
| `dotnet test … --filter "…GeoMatrix…\|…RecordedCases…\|RefinerVetoTests\|OverlapIdentityTests\|ReceiptBoxRefiner\|ReceiptTileMerge\|ReceiptTranscription"` | HEAD 3ca50b8 | 0 | 147 superati, 0 falliti, 2 ignorati (W1) |
| `dotnet build tests/bBasket.Api.Tests -c Release` con le sonde | `dev` / HEAD | 0 / 0 | 0 errori |
| `dotnet test … --filter "ReviewProbe.RefinerLevel\|ReviewProbe.Timing"` | `dev` / HEAD | 0 / 0 | output TSV |
| `dotnet test … --filter "ReviewProbe.Matrix\|ReviewProbe.Custom"` (PostgreSQL) | `dev` / HEAD | 0 / 0 | 488 esecuzioni per albero |
| `dotnet test … --filter "ReviewProbe2\|ReviewProbe3"` (merge con riga tagliata, dettagli) | `dev` / HEAD | 0 / 0 | output TSV |

Ambiente:
- .NET SDK 10.0.404;
- PostgreSQL 18.7 nel container usa e getta `bbasket-intreview-pg`, su porta casuale di 127.0.0.1, rimosso a fine lavoro;
- worktree temporanei rimossi.

Non eseguiti:
- suite completa: la esegue la CI;
- smoke Compose e UI: nessun cambio di API o frontend;
- foto reali e AI: vietate.
