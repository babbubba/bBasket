# Review di integrità degli importi — candidato GEO consolidato (829ec71/2230e62) vs baseline pre-GEO (f4e4b8c)

- Data: 2026-12-08. Revisore: subagente indipendente (Opus 5.5), sola lettura del codice prodotto, nessun commit/push, nessuna chiamata AI, nessuna foto reale.
- Prima sessione interrotta dal coordinatore; **ripresa** su richiesta esplicita del committente: le tre parti allora NON ESEGUITE sono state eseguite (parti 1–3 sotto).
- Metodo: sonde differenziali sintetiche, stesso sorgente sugli alberi confrontati; mapper reale (`ReceiptExtractionMapper.Apply`) su PostgreSQL usa e getta, ledger di dominio reale (`ReceiptLedger.Evaluate`); trascrittore finto (box = rettangolo che racchiude la riga proiettata), interprete oracolo dell'AmountMatrix; per i retry, pipeline end-to-end dell'host di test con trascrittore fixture.
- Sorgenti e output: `docs/reviews/20261208-GEO-integrity-probes/` (`*.cs.txt` sonde, `out-*.txt` output).

## Verdetto finale

**MERGEABLE WITH RESIDUALS.**

- Il candidato non produce **in nessun caso eseguito** un risultato economico peggiore della baseline: 60 casi differenziali (parte 1), 36 casi registrati (parte 2, output identici riga per riga), 5 scenari di retry con cambio d'impostazione (parte 3, nessun doppio conteggio).
- Unico peggioramento: **W1**, fail-closed e non economico (6/60 casi: ricevuta lunga normalizzata e dritta → NeedsReview/incompleta invece di Reconciled).
- I bloccanti **B1–B4** della review 2026-12-07 sono **davvero rimossi dal rollback**: ogni caso che li dimostra fallisce su 201b5f6 e passa su baseline/candidato.
- Restano difetti **preesistenti** (identici in baseline): R1, R2 (pagine non normalizzate), R3, S2, S3 (raffinatore corrente). Non bloccano questo merge perché non sono introdotti né peggiorati, ma R1/R2/R3 producono `Verified` falsi o doppio conteggio e vanno corretti prima di affidarsi alla pubblicazione automatica dei prezzi.

Nota del coordinatore: R3 ricontrollato sugli output `out-recorded-*.txt` (8 abbinamenti errati `Verified` per ciascuno dei quattro spostamenti, sui tre alberi). "`Verified` falso" qui significa che il controllo geometrico approva l'abbinamento con l'importo della riga vicina; perché finisca nella bozza serve che l'interprete citi quell'importo. Le sonde non dicono quanto spesso un modello reale disegni la colonna fuori posto.

### Cosa è cambiato rispetto al verdetto parziale

- Da "provvisorio su 54 casi" a provato su 60 + 36 + 5 casi.
- R1 e R2 **confermati presenti nel candidato** sulle foto ravvicinate non normalizzabili (prima solo ipotizzati).
- W1 quantificato: 6 casi, importo invariato.
- B1–B4 (e S4, S1 a 2°) **provati rimossi** dal rollback, discriminati sul codice rifiutato.
- **Nuovo residuo R3** (preesistente, anche su pagina normalizzata) e conferma di S1 ≥2,5°, S2, S3 nel codice corrente.
- Retry con cambio di normalizzazione: **nessun doppio conteggio**; i test esistenti non lo coprivano, coperto da nuova sonda.
- Osservazione F2b: CPU illimitata con box di altezza 10⁶ nel raffinatore corrente, non raggiungibile dal provider.

## Tabella differenziale (prima sessione, 54 casi; confermata dal run completo da 60 casi della parte 1)

Percorso derivato del candidato (normalizzazione non applicata o forzata off) = baseline in **54/54** casi (stesse righe, associazioni, ledger, anomalie): il codice condiviso è equivalente; i link visivi (G3) non cambiano il ledger.

| Caso | Baseline | Candidato (normalizzato) | Classe |
|---|---|---|---|
| S-H2-NEIGH a=-3° (celle separate, interprete prende l'importo della riga sotto) | **1 Verified falso** (A01 = 1,32, stampato 0,95) | 0 Verified falsi (Conflict/Unverified) | preesistente; rimosso solo se la pagina è normalizzata |
| L-H2-NEIGH a=-3° (40 articoli, 2 segmenti) | **1 Verified falso** + 1 riga duplicata | 0 falsi, 0 duplicati | idem |
| L-H0 jitter 3px a=2,5°/-3° | **righe duplicate Verified, doppio conteggio** (due 366,79 / 353,63 vs 326,20), copertura "complete", nessuna anomalia; solo il ledger segnala NeedsReview | 40/40, Reconciled | preesistente; rimosso se normalizzata |
| L-H2 a=2,5°/-3° | riga duplicata (copia senza importo, UnreadAmount) | 40/40 Reconciled | preesistente, segnalato |
| S-H2 a=5° | 12 Conflict, sconto perso (segnalato) | 12 Verified, Reconciled | migliorato |
| S-H2 a=1°/3°, keystone 0,08 a=1° | tutte Unverified | tutte Verified corrette | migliorato (qualità) |
| **L-H2/L-H0 a=0° (anche con jitter)** | Reconciled, complete | **NeedsReview, coverage incomplete, `ManualReviewRequired`** | **peggiorato dal candidato (fail-closed, non economico)** |
| T-*/TL-* (bordi carta fuori inquadratura) | R1/R2 presenti | geometry Skipped:edge_missing → **identico alla baseline, R1/R2 presenti** (parte 1) | preesistente, ancora presente |

Mappatura dei box verso il derivato (candidato, pagine normalizzate): in tutti i casi il box salvato contiene il centro del proprio elemento (0 fuori) e non copre il centro di altre righe (0). Sui casi ravvicinati `TL-H2-NEIGH` 10–11 box non contengono il proprio centro, identici sui due alberi (preesistente, solo visivo).

## Difetti residui (stato finale)

- **R1 (preesistente, presente nel candidato su pagine non normalizzate)**: pagina inclinata ~3°, celle descrizione/prezzo separate e interprete che cita l'importo della riga vicina danno un `Verified` falso (A01 = 1,32, stampato 0,95). Raggiunge i prezzi condivisi senza attestazione. Provato nel candidato: `T-H2-NEIGH-a-3`, `TL-H2-NEIGH-a-3` (parte 1). Meccanismo affine a S1/E10 (parte 2).
- **R2 (preesistente, presente nel candidato su pagine non normalizzate)**: la stessa riga letta nella sovrapposizione fra segmenti diventa due righe `Verified` e l'importo è contato due volte (dedup `OverlapRatio >= 0.8` fallita con 3 px di rumore su pagina inclinata). Provato: `TL-H0-jit3-a2,5` dà 349,03 contro 326,20; `TL-H0-jit3-a-3` dà 341,79. Lo intercetta solo il confronto col totale dichiarato; senza totale passa.
- **R3 (preesistente, tutte le pagine)**: il raffinatore corrente promuove a `Refined` una colonna descrizioni disegnata 0,8–1,1 passo fuori posto. Con prezzi in celle separate ogni riga diventa `Verified` con l'importo della riga vicina: E7c dà 8/8 `Verified` falsi su baseline, candidato e rifiutato. Stessa famiglia S2/S3 (E2 ±1,1, E3 0,8–1, E4/E4b).
- **W1 (introdotto dal candidato, fail-closed)**: la pagina normalizzata è ritagliata sulla carta, quindi l'ultimo segmento può contenere solo il piè di pagina. L'assembler marca un segmento senza righe `ManualReviewRequired` e incompleto, così la bozza va in NeedsReview su ricevute corrette (6/60 casi, importo invariato). La regola "segmento senza righe = incompleto" è preesistente; il candidato cambia quali ricevute la attivano.
- **F2b (preesistente, non raggiungibile)**: `ReceiptBoxRefiner.Refine` impiega più di 10 s, con CPU illimitata, su box di altezza 10⁶. Il convertitore del provider porta a box nullo ogni coordinata fuori griglia, quindi oggi l'input non arriva al raffinatore. Va comunque limitato se il raffinatore riceverà box da altre fonti.

## Comandi (exit code) — riepilogo

| Comando | Albero | Exit | Esito |
|---|---|---|---|
| `dotnet test tests/bBasket.Api.Tests/bBasket.Api.Tests.csproj --filter FullyQualifiedName~IntegrityProbe.GeoProbeTests` (60 casi) | baseline f4e4b8c (prima sessione) | 0 | `out-baseline-geo.txt` |
| idem | candidato 2230e62 | 0 | `out-candidate-geo.txt`, `compare-geo.txt` |
| `python3 -I compare.py` | — | 0 | derivato forzato = baseline 60/60 |
| `… --filter FullyQualifiedName~IntegrityProbe.RecordedCasesProbe` (32 test) | candidato / baseline / rifiutato 201b5f6 | 0 / 0 / 0 | `out-recorded-*.txt`; candidato = baseline |
| primo tentativo dello stesso run (F2b senza limite) | candidato | interrotto dopo >7 min (appeso), `timeout 150` → 124 | diagnosi F2b |
| `… --filter …RecordedCasesProbe.E7c` (4 test) | baseline / rifiutato / candidato | 0 / 0 / 0 | R3 |
| `… --no-build --filter FullyQualifiedName~ReceiptNormalizationFlowTests` (15 test, 5 PostgresFact) | candidato | 0 | tutti superati |
| `… --filter FullyQualifiedName~IntegrityProbe.RetrySettingChangeProbe` (5 scenari) | candidato | 0 | `out-retry-candidate.txt` |

Tutti i run usano `BBASKET_TEST_POSTGRES` sul container usa e getta `bbasket-intrev-pg-20261208` (postgres:18.7, porta casuale su 127.0.0.1), rimosso a fine lavoro. "Superato" di xUnit non è usato come prova: le sonde registrano il risultato e il giudizio è dato sugli output.

## Ripresa 2026-12-08 (richiesta esplicita del committente) — parte 1: run da 60 casi sul candidato

- Albero candidato ricreato a 2230e62 (rispetto a 829ec71 cambiano solo un commento in `ReceiptExtractorStage.cs` e un CSS); baseline f4e4b8c. Container usa e getta `bbasket-intrev-pg-20261208` (postgres:18.7, porta casuale su 127.0.0.1).
- Comando: `PROBE_OUT=… dotnet test tests/bBasket.Api.Tests/bBasket.Api.Tests.csproj --filter FullyQualifiedName~IntegrityProbe.GeoProbeTests` sul candidato → **exit 0**, 60/60 casi, 120 righe di output (percorso del candidato + percorso derivato forzato). Output: `20261208-GEO-integrity-probes/out-candidate-geo.txt`; confronto con `out-baseline-geo.txt` (run baseline già eseguito, exit 0): `compare-geo.txt` (script `compare.py.txt`, exit 0).
- **Percorso derivato forzato del candidato = baseline in 60/60 casi** (righe, stati, importi, ledger, copertura, note per riga identici).
- **Casi ravvicinati T-*/TL-* (bordi laterali fuori inquadratura)**: l'analyzer del candidato restituisce `Skipped:edge_missing` in tutti e 10; il candidato legge il derivato ed è identico alla baseline. Quindi i residui restano **provati nel candidato**:
  - **R1 confermato**: `T-H2-NEIGH-a-3` e `TL-H2-NEIGH-a-3` → A01 `Verified` a 1,32 (stampato 0,95) su entrambi gli alberi.
  - **R2 confermato**: `TL-H0-jit3-a2,5` → 3 righe duplicate `Verified` (A18–A20), dovuto 349,03 vs 326,20; `TL-H0-jit3-a-3` → 2 duplicati, 341,79. Ledger NeedsReview; in questi casi la copertura è "incomplete" perché l'ultimo segmento (solo piè di pagina) esce `MalformedOutput` dall'oracolo finto — limite della sonda, identico sui due alberi. Nella variante `L-H0-jit3` della baseline (stesso difetto) la copertura era "complete" senza anomalie: il doppio conteggio è intercettato solo dal confronto col totale dichiarato.
  - Nuovo dato preesistente: in `TL-H2-NEIGH-a±` 10–11 box salvati non contengono il centro del proprio elemento (celle separate su foto ravvicinata inclinata, 3 segmenti), identico sui due alberi; non copre centri di altre righe. Effetto solo visivo/evidenza, non economico.
- **W1 confermato e quantificato**: 6 casi normalizzati a 0° (`L-H2-a0`, `L-H0-a0` e le varianti jitter 3/5 px) passano da Reconciled/complete a NeedsReview/incomplete con `ManualReviewRequired` sul segmento di solo piè di pagina; importo dovuto invariato (326,20). Nessun altro caso peggiora.
- Nessun caso in cui il candidato abbia più Verified falsi, più righe perse/duplicate/errate o un dovuto diverso in peggio rispetto alla baseline. Miglioramenti come già riportati (S-H2 a 1°/3°/5°, keystone, L a ±2,5–3°, jitter).

## Ripresa — parte 2: casi registrati della review 2026-12-07 (E1–E10, E5*) su tre alberi

- Alberi: candidato 2230e62, baseline f4e4b8c, **codice G1/G2 rifiutato 201b5f6** (worktree staccato `review-int-rejected`, raffinatore `spatial-v3`). Stessa sonda `RecordedCasesProbe` (sorgente identico sui tre alberi, `RecordedCasesProbe.cs.txt`); dati sintetici, nessuna AI.
- Comandi: `PROBE_OUT=… dotnet test tests/bBasket.Api.Tests/bBasket.Api.Tests.csproj --filter FullyQualifiedName~IntegrityProbe.RecordedCasesProbe` → candidato **exit 0** (32 test), baseline **exit 0** (32), rifiutato **exit 0** (32); poi `--filter …RecordedCasesProbe.E7c` (caso aggiunto in questa ripresa) → exit 0 / 0 / 0 (4 test ciascuno). Output: `out-recorded-{candidate,baseline,rejected}.txt`.
- Nota di processo: il primo run è rimasto appeso >7 min al 100% CPU su F2b; isolato con `timeout` (exit 124) e reso diagnosabile (limite di 10 s per chiamata). Vedi sotto "F2b".
- **Candidato = baseline: output identici riga per riga** (raffinatore, merge e regole spaziali sono byte-identici). Ogni differenza sotto è quindi fra codice rifiutato e codice corrente.

| Caso (review 12-07) | Rifiutato 201b5f6 | Baseline = candidato | Classe |
|---|---|---|---|
| E1, E1b (dettaglio quantità + riga non letta) — B2 | righe successive `Refined` sulla riga sbagliata | tutte `Estimated`, nessun `Refined` | **rimosso dal rollback** |
| E7a (indizio quantità, celle separate) — B2 | 2 `Verified` falsi (DESC 4→importo riga 5, DESC 5→riga 6) | 0 `Verified` (solo Conflict) | **rimosso** |
| E2b 0,55/0,6 passo con riga dopo la tabella — B1 | tabella `Refined` spostata di una riga | `Estimated` | **rimosso** |
| E7b (colonna descrizioni 0,6 passo in basso) — B1 | **8 `Verified` falsi** (DESC k con importo k+1) | 0 `Verified` | **rimosso** |
| E6, E8, E8b (riga corta non rilevata / bordo tile) — B3 | righe `Refined` spostate | `Estimated` | **rimosso** |
| E5 (6 righe identiche nella sovrapposizione) — B4 | **5 righe, una persa in silenzio** | 6 righe | **rimosso** |
| E5b (righe simili) — B4 | 5 righe + `TileReadDisagreement` falso, incompleto | 6 righe, nessun conflitto | **rimosso** |
| E5d (stessa cella letta 1,29 / 1,20) — S4 | 2 righe `Single` (duplicato) | 1 riga `TileEconomicDisagreement` | **rimosso** |
| E10 2° (pagina inclinata, due colonne raffinate) — S1 | 9 `Verified` falsi | 0 | **rimosso** |
| E10 2,5° / 3° / −3° — S1 | `Verified` falsi (DESC k+1 con PRICE k) | **identici: `Verified` falsi** | **preesistente, ancora presente** |
| E2 ±1,1 passo; E3 riquadri cloud spostati 0,8–1 passo — S3 | `Refined` sulla riga vicina | **identico: `Refined` sulla riga vicina** | **preesistente, ancora presente** |
| E4, E4b (regioni adiacenti, una spostata di una riga) — S2 | `Refined` spostate, due righe sulla stessa riga stampata | **identico** | **preesistente, ancora presente** |
| **E7c (nuovo)**: colonna descrizioni spostata 0,8 / 1,0 / 1,1 / −1,1 passo, prezzi in celle separate esatte | 8 `Verified` falsi su 8 | **8 `Verified` falsi su 8, identici** | **preesistente (R3), ancora presente** |
| F2b: box degeneri su `Refine(byte[])` | 0 eccezioni, 0 lenti | 0 eccezioni; **3 input con altezza 10⁶ superano 10 s** (CPU illimitata) | preesistente; **non raggiungibile** dal provider: `AiBoundingBoxJsonConverter` riduce a box nullo ogni coordinata fuori dalla griglia 0..1000 |

Conclusione parte 2:
- **B1, B2, B3, B4 sono davvero rimossi dal rollback**: ogni caso che li dimostra fallisce sul codice rifiutato 201b5f6 e passa su baseline e candidato. Lo stesso vale per S4 e per S1 a 2°.
- **Ancora presenti (preesistenti al GEO, identici nel candidato)**: S1 a ≥2,5° (E10), S2 (E4/E4b), S3 (E2 ±1,1, E3 0,8–1). Nuovo caso E7c (**R3**): il raffinatore corrente promuove a `Refined` una colonna descrizioni disegnata dal trascrittore 0,8–1,1 passo fuori posto e, con importi in celle separate, ne escono `Verified` falsi su tutte le righe (DESC k con l'importo della riga k+1). Con riquadri `Estimated` non raffinati lo stesso layout non dà alcun `Verified` (E7b unrefined): la promozione è la causa. Mitigazioni osservate a valle: l'importo rimasto senza descrizione resta orfano (UncoveredAmount) e la riconciliazione col totale non torna; nessuna delle due impedisce che le singole righe risultino `Verified`.
- R1 della parte 1 è lo stesso meccanismo di S1/E10 misurato sull'intera pipeline; R3 è indipendente dall'inclinazione e vale anche su pagina normalizzata.

## Ripresa — parte 3: pin della geometria e retry con impostazione di normalizzazione cambiata

**Test esistenti eseguiti**: `ReceiptNormalizationFlowTests` sul candidato, exit 0, 15/15. Comprende:
- `Pinned_normalized_page_survives_a_retry_and_a_disabled_switch` (10 s);
- `Transient_normalizer_failure_keeps_the_job_on_the_derivative_across_attempts` (11 s);
- `Tilted_photo_is_transcribed_normalized_…`;
- `Page_that_cannot_be_normalized_…`;
- `Page_space_pins_round_trip_…`.

**Coprono il rischio economico? No, solo in parte.** Verificano:
- numero di tentativi e contenuto del pin;
- che la geometria delle osservazioni coincida con il piano;
- che non ci siano errori né `CheckpointMismatch`;
- il numero di chiamate per segmento.

Il cambio d'impostazione è provato solo chiamando direttamente `ResolvePinnedAsync` con opzioni disabilitate, non con un vero secondo tentativo a impostazione cambiata. Nessuno dei due test controlla le righe della bozza, gli importi, i duplicati o il dedup della sovrapposizione. Il fixture emette una sola riga per segmento con lo stesso box a y=0,4, fuori dalla sovrapposizione, quindi un doppio conteggio fra segmenti non potrebbe emergere.

**Sonda aggiunta** `RetrySettingChangeProbe` (solo candidato; sorgente in `RetrySettingChangeProbe.cs.txt`). È end-to-end: upload, job, worker reale, mapper, persistenza.
- Foto sintetica lunga e inclinata, pianificata in 2 segmenti.
- Il trascrittore fixture legge tre righe: `ITEM A 1,00` solo in s0, `ITEM OVERLAP 2,50` nella banda di sovrapposizione letta da entrambi i segmenti, `ITEM B 3,00` solo in s1.
- Verità: 3 righe, 6,50.
- Il primo read di s1 fallisce in modo transitorio (s0 resta in checkpoint). **Fra i due tentativi** si cambia l'impostazione nel singleton vivo usato dal worker, oppure si rimuove la geometria pinnata.

| Scenario | Pin | Esito tentativo 2 | Righe / contati | Duplicati | Segnali |
|---|---|---|---|---|---|
| normalizzata, retry semplice | normalizzato | s0 da checkpoint, s1 normalizzato | 3 / 6,50 | 0 | — |
| normalizzata, poi `Enabled=false` | normalizzato | pin rispettato, s1 normalizzato | 3 / 6,50 | 0 | — |
| `Enabled=false`, poi `true` | derivato | resta sul derivato | 3 / 6,50 | 0 | — |
| normalizzata, riga geometria cancellata | normalizzato | ricade sul derivato: s0 `CheckpointMismatch` (non riletto), s1 derivato | 2 / 5,50 (`ITEM A` mancante) | 0 | `CheckpointMismatch`, incompleto |
| normalizzata, oggetto normalizzato cancellato | normalizzato | s1 `DerivedImageUnavailable` | 2 / 3,50 | 0 | `DerivedImageUnavailable`, incompleto |

Conclusione parte 3:
- Fra due tentativi dello stesso job **non c'è doppio conteggio né importo sbagliato** in nessuno scenario. Il pin per job tiene a impostazione cambiata in entrambe le direzioni; il codice di `ResolvePinnedAsync` non consulta `Enabled`.
- Quando lo spazio pinnato non è più disponibile, il sistema perde righe ma **lo segnala** (`CheckpointMismatch` / `DerivedImageUnavailable` + incompleto): fail-closed. In quei casi il job risulta `Succeeded` e la segnalazione è nella bozza.
- **NON ESEGUITO**: due job distinti sulla stessa ricevuta (rielaborazione) a impostazione cambiata. I checkpoint sono per job (`JobId`); come la bozza di un nuovo job si combini con quella precedente non è stato verificato in questa review.

## Cosa le sonde sintetiche non mostrano

Comportamento reale di un modello di visione sull'immagine normalizzata (box, letture, righe tagliate), curvature/pieghe non proiettive, ombre, foto reali; il trascrittore finto produce testo sempre corretto.
- Le sonde non mostrano se un modello reale sbagli davvero di 0,8–1 passo una colonna (R3), né con quale frequenza: dimostrano solo cosa fa il codice quando succede.
- Nei casi TL-* l'ultimo segmento (solo piè di pagina) esce `MalformedOutput` dall'oracolo finto: è un limite della sonda, uguale sui due alberi, e rende "incomplete" la copertura di quei casi.
- La sonda di retry usa il trascrittore fixture dell'host di test (nessun modello) e cambia l'impostazione via reflection sul singleton: equivale a un cambio di configurazione a caldo, non a un riavvio con configurazione diversa (che però, per il pin, segue lo stesso percorso di codice).

## Criteri di accettazione per reintrodurre G1/G2

1. Sonde E1–E10, E5* della review 2026-12-07 ed E7c di questa review tutte senza `Refined` su riga sbagliata e senza `Verified` falsi, eseguite nel CI come test discriminanti (il caso falso deve fallire sul codice rifiutato).
2. Matrice differenziale di questa review (inclinazione ±3°, keystone, jitter fra chiamate, celle separate, interprete NEIGH) senza aumento di Verified falsi, righe perse/duplicate o doppio conteggio rispetto al codice corrente, su pagina normalizzata e non.
3. Merge per sequenza: nessuna riga persa con righe identiche/simili; in caso di dubbio `Incomplete` o conflitto, mai fusione silenziosa.
4. Proprietario unico per riga stampata; `Refined` solo con evidenza fisica su entrambi i lati.
