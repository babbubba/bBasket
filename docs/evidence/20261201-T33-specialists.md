# T33 — pilota annotato degli specialisti AI su stack privato reale

Data: 2026-12-01. Ramo `feature/t33-specialist-smoke` da `dev` `1c265ad`. Stack Docker isolato HTTPS + PostgreSQL 18.7, backend identico a `dev` (nessuna modifica backend dopo `00fab86` salvo la correzione T33 sotto), Sparky privato: `LFM2.5-VL-3B-GGUF` per `ReceiptTranscriber`, `Qwen3.5-35B-A3B-GGUF` per gli altri quattro specialisti, selezionati dal pannello admin (5 selezioni, contratti `receipt-layout-v1`, `receipt-interpret-v4`, `product-resolve-v2`, `merchandise-classify-v2`, `nutrition-extract-v2`). Account sintetici. Foto, risultati grezzi, testi di riga e script restano fuori dal repository; qui solo codici e conteggi. Tutto l'upload passa dalla PWA reale (Chrome headless); le letture usano le API autenticate.

**Stato: INCOMPLETO nei punti segnalati come tali.** Nessuna metrica statistica o soglia: campioni piccoli, un solo provider.

## Campione e annotazione
Sei scontrini reali (R1–R6), 4 insegne (A = discount alimentare con R2/R4/R6, B = ipermercato R3, C = discount R5, D = bar R1). Annotazione manuale a vista: righe articolo stampate.

| Scontrino | Insegna | Righe stampate | Righe estratte | Data | Totale dichiarato | Esercente letto | Copertura |
|---|---|---:|---:|---|---|---|---|
| R1 | D bar | 3 | 3 | ok | ok | ok | completa |
| R2 | A | 9 | 9 | ok | ok | ragione sociale invece dell'insegna | incompleta (`IncompleteCoverage`, `DroppedReference` sul totale) |
| R3 | B | 4 (+1 sconto) | 4 (sconto come componente) | ok | ok | **errato**: letto un testo della maglia sullo sfondo | completa |
| R4 | A (lungo) | 34 | 34 | ok | ok | ragione sociale | completa; somma righe superiore di 1,00 al totale (non indagato) |
| R5 | C (lungo, sconti) | 26 (+9 sconti) | 27 | ok | ok | ragione sociale | incompleta; somma righe differisce di −0,79 (non indagato) |
| R6 | A (ritagliato a destra) | 9 | 6 | ok | **assente** (importo tagliato) | ragione sociale | incompleta |

Campione piccolo: 2 insegne ricorrenti non raggiunte (solo A ha 3 scontrini). R1 e R3 erano già stati usati per la messa a punto in G3 (non sono holdout); R2, R4, R5, R6 non erano nei casi di tuning di G3. Etichette: le 4 della G5 (6 foto).

## Per specialista
Chiamate e latenza dai log del provider (`AI <specialist> ... Provider N ms`), esecuzioni R1–R6 + ripetizioni R4b, R5b, R6d, R2d (10 estrazioni). I log delle esecuzioni R6b, R6c, R2c sono andati persi alla ricreazione del container (solo conteggi chiamate da review JSON).

| Specialista | Reale/fake | Chiamate (n) | Esiti | Latenza provider mediana / max | Token out max | Limiti osservati |
|---|---|---:|---|---|---:|---|
| ReceiptTranscriber (LFM2.5-VL-3B) | reale (fake: suite) | 10 (1 per scontrino) | Validated 10 | 18,3 s / 27,4 s | 1961 | Può leggere testo di sfondo come esercente (R3); omette importi ai bordi tagliati (R6); copertura incompleta su R2/R5/R6 |
| ReceiptExtractor (Qwen3.5, riferimenti) | reale | 10 | Validated 10 | 23,0 s / 49,4 s | 3011 | Totale tagliato (R2, R5, R6) scartato con `DroppedReference` invece di fallire; scontrini lunghi 47–49 s |
| ProductResolver | reale | 14 | Validated 10, Truncated 2, InvalidOutputReference 1, InvalidSchema 1 | 13,7 s / 53,2 s (validate: 9,5 s mediana) | 3309 | **Difetto**: lotti da 20 righe falliscono 4/4 (vedi sotto); lotti ≤ 9 righe 10/10 validati; non determinismo tra run identici (R2: 0 proposte nel primo run, 5 proposte in R2d); il motivo di `Unknown` non è persistito |
| MerchandiseClassifier | reale | 9 | Validated 9 | 8,8 s / 16,4 s | 947 | Riceve solo proposte del resolver o noti non classificati: se il resolver dà `Unknown` su tutte le righe (R2) non classifica nulla |
| NutritionExtractor | reale, rieseguito | 4 (1 per caso) | Validated 4 | 27,2–28,5 s (1 foto), 42,9 s (3 foto) | 2075 | Vedi tabella etichette |

Tempi foto→revisione (stessa misura di G3/T18, non SLA, 20 s non è gate): mediana 71 s, massimo 145 s (R4b); breve 47–56 s, lunghi 112–145 s. Token input/output dai log: trascrittore 1960–2492/558–1961, estrattore 1460–3621/660–3011, risolutore 447–1799/211–3309, classificatore 848–3632/185–947.

### Chiamate per scontrino (da review JSON, `resolution.calls`)
| Esecuzione | Righe | Resolver (righe/chiamate) | Classificatore (item/chiamate) | Budget usato/8 | Esito risoluzione |
|---|---:|---|---|---:|---|
| R1 | 3 | 3/1 | 3/1 | 4 | Complete |
| R2 | 9 | 7/1 | 0/0 | 3 | Complete (tutte `Unknown`) |
| R3 | 4 | 4/1 | 3/1 | 4 | Complete |
| R4 | 34 | 23/2 | 3/1 | 5 | Partial (`ResolverFailed`: 30 righe) |
| R5 | 27 | 21/2 | 1/1 | 5 | Partial (26 righe) |
| R6 | 6 | 6/1 | 6/1 | 4 | Complete |

## Alias noto: nessuna chiamata testuale; ignoto: classificazione
Setup (curatore, API): catena A con alias dell'esercente letto e negozio con l'indirizzo stampato, due famiglie merceologiche (bibite zero, barrette proteiche). Dal primo scontrino R6 (bozza `R6b`, negozio ora `Matched`) il proprietario autorizza Catalog+Alias, crea tre proposte `from-line` (barretta, cola zero → classificate; caffè → prodotto senza famiglia), le invia, il curatore approva: 3 alias `Verified` (validi dalla data dello scontrino, 2025-12-03).

| Esecuzione | Alias trovati | Noti classificati saltati | Resolver (righe/chiamate) | Classificatore (item/chiamate) |
|---|---:|---:|---|---|
| R6 prima della curatela | 0 | 0 | 6/1 | 6/1 |
| R6d dopo la curatela (stessa foto) | **3** (`VerifiedAlias`) | **2** | **3/1** (solo le 3 righe ignote) | **4/1** = 3 ignote + 1 noto non classificato |
| R2d (stessa insegna, data 2025-11-03 < validità alias) | 0 | 0 | 7/1 | 5/1 |

Esito: le righe note e classificate non producono né resolver né classificatore (PASS, live); la riga nota non classificata arriva solo al classificatore (PASS); le righe ignote passano da resolver e classificatore (PASS: R1, R3, R6, R4, R5 proposte `Propose`). R2d non beneficia degli alias perché la validità è datata (comportamento voluto, non difetto). Anche R6c (identico a R6d) ha dato 3 alias, 2 saltati, resolver 3/1, classificatore 4/1 (solo conteggi). Invariante deterministico in fake: `G3AcceptanceTests` (resolver 0/classificatore 0 per il noto classificato), suite 330/330.
Limite: nessun secondo scontrino reale della stessa insegna con righe in comune e data successiva alla validità: il riuso è provato sulla stessa foto riletta, non su un secondo documento (carenza di campione).

## Difetto trovato: lotti ProductResolver da 20 righe
- Prima: output limitato a 2048 token, `Truncated` (R4, R5: 32,8 s di chiamata, nessun output) → persi tutti i suggerimenti del lotto (30/34 e 26/27 righe `ResolverFailed`, nessuna perdita di dato economico).
- Correzione piccola (commit `02abc51`): budget output 4096 token + test guardia `Output_budget_fits_a_full_batch_at_the_measured_live_cost_per_line`. Verificata live con ricostruzione dell'API dello stack (immagine con la sola modifica): la troncatura sparisce (3134 e 3309 token emessi) **ma i due lotti da 20 righe falliscono comunque**: R4b `InvalidOutputReference` (ID riga non presente), R5b `InvalidSchema` (pattern `lineId`: GUID copiato male). Lotti piccoli (≤ 9 righe) 10/10 validati.
- **Aperto** (non corretto, tocca spec 05 «20 item/batch» e il budget di job): validazione per elemento anziché per lotto, oppure lotti da ~8–10 righe, oppure ID locali brevi. Segnalato per decisione del coordinatore.

## Etichette (NutritionExtractor, rieseguite sullo stesso stack, immagine con correzione)
| Caso | Foto | Chiamate | Stato | Valori corretti | Pesi attesi/corretti/extra | Provider |
|---|---:|---:|---|---|---|---|
| biscotti | 1 | 1 | NeedsReview | 9/9 | 1/1/0 | 28,5 s |
| olive | 1 | 1 | NeedsReview | 9/9 | 0/0/0 | 27,2 s |
| mais | 1 | 1 | NeedsReview | 9/9 | 0/0/0 | 27,4 s |
| tonno | 3 | 1 | NeedsReview | 8/8 | 2/2/0 | 42,9 s |
Identico a [G5](20261201-G5-live-smoke.md). Limiti invariati: nessuna porzione/tracce/«meno di» osservabili con queste etichette (coperte dai test T30/T31).

## Reale vs fake
Reale: tutti i risultati sopra (Sparky, PWA, API). Fake: nessuna nuova esecuzione; riferimento `G3AcceptanceTests` e suite 330/330 (`run-tests.ps1`, PostgreSQL 18.7, exit 0).

## Non coperto / carenze di campione
- Nessun A/B, OCR comparativo, repair o tool calling (non richiesti).
- Un solo campione per caso salvo R2/R4/R5/R6 ripetuti; variabilità del modello osservata (R2); nessun intervallo di confidenza.
- Latenza fine per R6b/R6c/R2c persa (log del container sostituito); le etichette non registrano latenza fine nel report G5 (qui sì).
- Scontrini R4/R5: differenza somma righe vs totale non indagata; conferma/storico PWA non rieseguiti (già G3/T18).
- Insegne C e B senza secondo scontrino; nessuna curatela su B/C.
