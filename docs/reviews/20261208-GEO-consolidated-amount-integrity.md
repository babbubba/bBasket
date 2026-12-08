# Review di integrità degli importi — candidato GEO consolidato (829ec71) vs baseline pre-GEO (f4e4b8c)

- Data: 2026-12-08. Revisore: subagente indipendente (Opus 5.5). Sessione interrotta dal coordinatore: parte del piano NON ESEGUITA (vedi sotto).
- Metodo: sonde differenziali sintetiche (nessuna foto reale, nessuna chiamata AI), stesso sorgente su entrambi gli alberi; mapper reale (`ReceiptExtractionMapper.Apply`) su PostgreSQL usa e getta, ledger di dominio reale (`ReceiptLedger.Evaluate`); trascrittore finto (box = rettangolo che racchiude la riga proiettata), interprete oracolo dell'AmountMatrix.
- Sorgenti e output: `docs/reviews/20261208-GEO-integrity-probes/`.

## Verdetto

**MERGEABLE WITH RESIDUALS (provvisorio, limitato ai casi eseguiti).**
Nei 54 casi eseguiti il candidato non produce mai un risultato economico peggiore della baseline (nessun Verified falso, nessuna riga persa o duplicata in più). Unico peggioramento osservato: falso "incompleto" (fail-closed) su ricevute lunghe normalizzate. I difetti gravi osservati sono **preesistenti** nella baseline e restano nel candidato quando la pagina non viene normalizzata.

## Tabella differenziale (54 casi, run 1; esito identico nel run 2 per i 42 casi comuni)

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
| T-* (bordi carta fuori inquadratura) | — | geometry Skipped:edge_missing → identico alla baseline | invariato |

Mappatura dei box verso il derivato (candidato): in tutti i casi il box salvato contiene il centro del proprio elemento (0 fuori) e non copre il centro di altre righe (0).

## Difetti residui

- **R1 (preesistente, aperto nel candidato quando non normalizza)** — pagina inclinata ~3° con celle descrizione/prezzo separate e interprete che cita l'importo della riga vicina: `Verified` falso, che raggiunge i prezzi condivisi senza attestazione. Scenario: `S-H2-NEIGH-a-3` sulla baseline. Nel candidato resta per foto ravvicinate (carta che tocca i lati: analyzer `Skipped`) — caso `T-H2-NEIGH-a-3`/`TL-H2-NEIGH-a-3` scritto ma **NON ESEGUITO** sul candidato.
- **R2 (preesistente)** — lettura duplicata della stessa riga nella sovrapposizione fra segmenti (dedup `OverlapRatio >= 0.8` fallita con pochi px di rumore su pagina inclinata): due righe `Verified`, importo contato due volte, copertura "complete", nessuna anomalia; solo la riconciliazione con il totale dichiarato lo intercetta (se il totale manca, passa). Residuo nel candidato per pagine non normalizzate (`TL-H0-jit3-*` NON ESEGUITO).
- **W1 (introdotto dal candidato, fail-closed)** — la pagina normalizzata è ritagliata sulla carta: l'ultimo segmento può contenere solo il piè di pagina; l'assembler marca un segmento senza righe `ManualReviewRequired` + incompleto → bozza NeedsReview su ricevute corrette (`L-H2-a0`, `L-H0-a0`). Nessun importo errato. La regola "segmento senza righe = incompleto" è preesistente; il candidato cambia quali ricevute la attivano.

## Comandi (exit code)

- `dotnet build tests/bBasket.Api.Tests` baseline/candidato: 0/0.
- `dotnet test --filter FullyQualifiedName~IntegrityProbe.GeoProbeTests` baseline: 0 (42, poi 54, poi 60 casi); candidato: 0 (42, poi 54 casi). Con `BBASKET_TEST_POSTGRES` su container usa e getta `bbasket-intrev-pg-20261208`.
- Run da 60 casi sul candidato e `RecordedCasesProbe` (ri-esecuzione E1–E10 della review 2026-12-07) su entrambi: **NON ESEGUITI** (interrotti a fine sessione). Il refiner/merge/regole sono byte-identici, quindi l'esito sarà identico sui due alberi; la classificazione "rimosso dal rollback" dei bloccanti B1–B4 resta **non provata** da questa sessione. Dal log storico `probe-31af3dc-E10.txt` (codice pre-G1 = baseline): E10 a 2°/2,5°/3°/-3° dà `Verified` falsi → preesistente.
- Test esistenti di retry/pin (`Pinned_normalized_page_survives_a_retry_and_a_disabled_switch`, `Transient_normalizer_failure_...`): **NON ESEGUITI**.

## Cosa le sonde sintetiche non mostrano

Comportamento reale di un modello di visione sull'immagine normalizzata (box, letture, righe tagliate), curvature/pieghe non proiettive, ombre, foto reali; il trascrittore finto produce testo sempre corretto.

## Criteri di accettazione per reintrodurre G1/G2

1. Sonde E1–E10 e E5* della review 2026-12-07 tutte senza `Refined` su riga sbagliata e senza `Verified` falsi, eseguite nel CI come test discriminanti (il caso falso deve fallire sul codice rifiutato).
2. Matrice differenziale di questa review (inclinazione ±3°, keystone, jitter fra chiamate, celle separate, interprete NEIGH) senza aumento di Verified falsi, righe perse/duplicate o doppio conteggio rispetto al codice corrente, su pagina normalizzata e non.
3. Merge per sequenza: nessuna riga persa con righe identiche/simili; in caso di dubbio `Incomplete` o conflitto, mai fusione silenziosa.
4. Proprietario unico per riga stampata; `Refined` solo con evidenza fisica su entrambi i lati.
