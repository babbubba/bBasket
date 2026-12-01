# Evidenza X2 — integrazione A2+B2+C2 e smoke live integrato

- Data: 2026-12-01. Branch `feature/x2-acquisition-fixes`, codice verificato `5331147` (merge A2 `6594a76`, C2 `24a82b1`, B2 `09850f3` + 3 correzioni di consolidamento).
- Stack isolato `bbasket-x2-live-826b7f9` (immagini costruite dal branch a `826b7f9`; la correzione `5331147` cambia solo un'anomalia di valuta, vedi sotto), account sintetici, Sparky reale con il profilo privato, modelli invariati: ReceiptTranscriber `LFM2.5-VL-3B-GGUF`, ReceiptExtractor/ProductResolver/MerchandiseClassifier/NutritionExtractor `Qwen3.5-35B-A3B-GGUF`. `bbasket-personal` non toccato.
- Dati reali (foto, risposte, JSON di revisione, screenshot) solo nella cartella privata `pipeline-20261201\X2live\`; qui solo conteggi e misure.

## Test automatici

| Comando | Ambiente | Exit | Esito |
|---|---|---|---|
| `run-tests.ps1 -Name x2int` (suite completa) dopo il merge B2+C2 e le correzioni budget/fusione | SDK 10.0.404 + PostgreSQL 18.7 effimero | 0 | 424/424 |
| idem dopo la correzione valuta (`5331147`) | idem | 0 | 425/425 |
| `npm run lint`, `typecheck`, `api:check`, `build` (`src/frontend`) | Node host | 0/0/0/0 | PASS |
| OpenAPI esportato dal backend consolidato (host Development) vs `openapi/api-v1.json` | test temporaneo non committato | 0 | identico salvo `servers` (lasciato) |

## Correzioni di consolidamento

1. Budget: `ResolutionCalls` 4 → 6 (lotti resolver da 10 righe: 60 righe coperte) e `MaxCallsPerJob` 28 → 30, così la quota di estrazione resta 22 chiamate (11 segmenti a tile singola). Validazione e test aggiornati; nessun conteggio di chiamate di estrazione cambiato.
2. Fusione dei tile (difetto R5 di A2): due letture della stessa riga fisica al taglio (stessa posizione e ruolo) in cui una è sottoinsieme stretto dell'altra (celle uguali o vuote, oppure parole in sottosequenza) diventano una riga con la lettura più completa, nella posizione assegnata dal taglio. Letture discordanti o righe distinte non si fondono mai. Test sintetici nuovi.
3. Un fatto `Currency` citato su una riga senza token valuta (succede sul totale quando il simbolo € è solo nell'intestazione di colonna) è un avviso, non un'anomalia "dato non registrato" da reinserire.

## Smoke live (PWA reale, upload → estrazione → revisione)

| Doc | Righe | Importi null | Totale letto | Intestazione (insegna, ragione sociale, P.IVA, indirizzo, data, ora, documento) | Pagamenti | Anomalie | Resolver | Durata |
|---|---|---|---|---|---|---|---|---|
| DPiù webp | 9 (2 barrette, 2 bibite, shopper) | 2 (bibite sbiadite, `UnreadAmount`) | sì, corretto | tutti presenti e corretti | Voucher 20,00 + Card 1,92, nessun doppio conteggio | 3 (2 `UnreadAmount`, 1 valuta, ora avviso) | 1 chiamata, 7 righe, valida | 82,9 s |
| R1 bar | 3 | 0 | sì | completi | contante + resto corretti | 0 | 1 chiamata valida | 38,3 s |
| R2 discount | 9, 5 annotazioni | 0 | sì | completi | **errati**: Card + Cash con resto invece di Ticket + elettronico, nessun segnale | 0 | 1 chiamata valida | 77,7 s |
| R3 ipermercato | 4 | 0 | sì | completi; P.IVA con 10 cifre (lettura) | Voucher | 2 `UncoveredAmount` (righe footer, rischio noto di B2) | 1 chiamata valida | 76,0 s |
| R4 discount lungo | 35 (prima 34) | 0 | sì | completi | Card + Voucher | 2 `DroppedField` | 3 chiamate valide (prima 2, una `Failed:Truncated`) | 195,3 s |
| R5 discount con sconti | 27 + 9 sconti come componenti (calcolato 41,65 vs 41,66: una bibita letta 0,98) | 1 (riga fantasma duplicata al taglio, esplicita) | sì | completi | **Card ripetuta due volte** (segnalata `RepeatedPaymentAmount`) | 13 (12 `UncitedRow` rumore dallo scontrino POS) | 3 chiamate valide (prima 2, una `Failed:Truncated`) | 183,7 s |
| R6 (= DPiù ritagliato) | 9 | 2 | sì (prima: null) | completi | **20,00 contati due volte** (Card + Voucher, segnalato `RepeatedPaymentAmount`, 2 `DroppedEvent`) | 5 | 1 chiamata valida | 81,5 s |

Prima/dopo (stessi file, risultati T33 pre-X2): R6 da 6 righe e totale assente a 9 righe e totale letto; insegna corretta su R2/R4/R6 (prima la ragione sociale); R4/R5 resolver da `Partial` con `Failed:Truncated` a `Complete`; nessuna riga persa in silenzio sui 7 documenti.

### Chiamate e token (log `AiHarness` dell'api, tutte `Validated`)

| Specialista | Chiamate | Token in/out (intervallo) | Durata provider |
|---|---|---|---|
| ReceiptTranscriber (LFM) | 11 (2 tile per DPiù/R2/R5/R6) | 1452–1960 / 458–1961 | 7,1–27,5 s |
| ReceiptExtractor (Qwen) | 7 | 1806–4578 / 728–3410 | 12,6–57,5 s |
| ProductResolver (Qwen, v3, lotti da 10) | 11 | 486–842 / 128–1142 | 2,3–18,7 s |
| MerchandiseClassifier (Qwen) | 9 | 845–9613 / 201–3169 | 3,7–55,4 s |

Budget per lavoro: 10–11 chiamate fissate, 4–8 usate. Durata massima osservata 195 s per un documento lungo, entro la scadenza fissa di 10 minuti; nessun `DeadlineExpired`.

### Geometria

Evidenze per qualità del box (API): DPiù 41 Detected + 13 Refined; R1 23/7 Refined/2 Estimated; R5 13 Refined, 42 Estimated; R3 87 Detected. `boxQuality` arriva al client generato e alla UI (riquadri pieni rilevati/affinati, tratteggiati stimati); sullo screenshot DPiù i riquadri coincidono con le righe stampate. Il refiner opera sul JPEG del tile prima del riporto al segmento (`ReceiptTranscription.ReadAsync`).

### PWA

Revisione di DPiù, R2, R5 a 1280 px (100%), 170%, 200% e mobile 390 px (DPR 3): nessuno scorrimento orizzontale, data visibile e valorizzata in tutti i casi, pagamenti e annotazioni mostrati. La data mancante del primo collaudo non si riproduce con build corrente (ipotesi: build PWA vecchia in cache, non dimostrata).

## Difetti residui

1. Pagamenti: interpretazione non deterministica del footer. R2 letto come contante con resto (somma 10,00 ≠ 14,82) senza alcun segnale, perché il ledger segnala la differenza per difetto solo con pagamenti marcati completi. R5/R6 contano due volte il dettaglio del footer (segnalato con `RepeatedPaymentAmount`). Proposta: segnalare sempre `PaymentMismatch` per difetto nelle bozze estratte (cambio di ledger, da decidere).
2. `UncitedRow` falsi positivi sulle righe tecniche della ricevuta POS stampata sotto (12 su R5).
3. Riga fantasma con importo null quando i due tile leggono la stessa riga con testo diverso (R5): esplicita, da cancellare a mano.
4. Ragione sociale stampata insieme alla P.IVA sulla stessa riga resta testo stampato intero (invariante "testo stampato intatto").
5. Store: con una catena creata dal curatore con alias = insegna letta (v5), R2 rieseguito passa da `UnknownChain` a `NoStoreMatch`: la catena è agganciata, il punto vendita no perché l'indirizzo letto differisce di un carattere da quello registrato (match esatto). Lo stesso replay R2 ripete identico l'errore dei pagamenti (deterministico a T=0).
6. Riquadri stimati molto densi (R5) coprono la tabella nella vista originale.
