# Handoff X2-C2 / geometria, UI evidenze, resolver v3 / subagente (fase 2, implementazione)

- Timestamp UTC: 2026-12-01 (sessione 16:55-17:25 circa)
- Parent session ID / task packet path: coordinatore X2, `pipeline-20261201/PHASE2.md` e `BRIEF.md` (privati, fuori Git)
- Handoff file destination and transfer to coordinator (source + canonical path): `docs/handoffs/20261201-X2-C2-geometry-resolver.md` nel worktree `bBasket-x2c`, branch `feature/x2-c-geometry-resolver`
- Active lock paths / claimed UTC: nessuno
- Autore/role: subagente X2-C2
- Requested / actual model ID and effort: Unknown (non esposto)
- Escalation / delegation count: nessuna / 0
- Usage metrics: NOT AVAILABLE per i token dell'agente. Chiamate Sparky (4) nella sezione Test.
- Branch/worktree, start HEAD, end HEAD: `feature/x2-c-geometry-resolver`, worktree `bBasket-x2c`; start `05b0758`, commit `10b4973` (resolver), `2f39125` (refiner), `8455091` (UI), più il commit di questo handoff
- Assigned task, R IDs, gate, owner: X2-C2 (raffinatore geometrico, UI evidenze, resolver v3); nessun gate
- Stato proposto: DONE candidate
- Handoff precedenti consultati: `20261201-X2-C-geometry.md`, `20261201-X2-B-semantics.md` (sezione D), AGENTS.md (baseline 3.4)
- Spec/ADR e versione consultate: nessuna modifica di requisiti

## Scope e risultato

1. `ReceiptBoxRefiner.Refine` implementato (SkiaSharp, un solo decode, lato lungo <= 2400 px). Gruppi = righe `Estimated` contigue con stessa x/larghezza/altezza di quota e y consecutive (regione ricostruita dalle quote). Per ogni gruppo: maschera d'inchiostro a contrasto locale (pixel < media locale - 40, media > 120, raggio = lato lungo/100 limitato a 8..30), proiezione orizzontale, picchi/valli, fusione di bande spezzate (stesso rigo a due picchi: gap <= 0,1 passo e altezza totale <= 0,95 passo). Affinamento accettato SOLO se: numero di bande nella regione (centro entro +-0,25 passo dai bordi) = numero di righe; ogni spostamento <= 0,5 passo; altezza banda tra 0,2 e 1,25 passo; ogni banda ha inchiostro nella x della regione. Poi riga i -> banda i, y/altezza dalla banda, x dall'estensione dell'inchiostro, `Quality=Refined`, padding 1 px. Altrimenti il gruppo resta invariato. `Detected` e righe senza box mai toccate; stesse righe, ordine, testo, ruolo, celle. Immagine non decodificabile = layout invariato (stessa istanza).
2. UI `receipt-evidence.*`/`receipts.css`: la qualita' viene da `boxQuality` (lettura tollerante, il client generato non ha ancora il campo: nessuna modifica al client). `Detected`/`Refined` = riquadro pieno, zoom 170 e centratura; `Estimated`, null o valore sconosciuto = tratteggiato, aria-label "posizione stimata", zoom 100 (nessuno zoom-in), nessuna centratura: scorre solo se il riquadro e' fuori dalla fascia centrale; la lista frammenti dice "Posizione precisa/stimata/sconosciuta/solo per sezione". Nessuna compensazione CSS.
3. Resolver `product-resolve-v3` (dettagli in Modifiche). Il replay live conferma schema valido e riferimenti corretti.
4. Replay live: 4 chiamate Qwen (limite 6), tutte schema-valide, 0 ID non ammessi, 0 candidati non validi.

Misure IoU contro il ground truth privato (stesso metodo di X2-C: IoU con il riquadro stretto del testo; il refiner C# reale applicato all'immagine inviata, ritaglio JPEG 90 per il caso "ritaglio alto"):

| Caso | Righe stimate rifinite | IoU mediana prima -> dopo | IoU >= 0,50 prima -> dopo | Note |
|---|---|---|---|---|
| DPiu ritaglio alto 1080x1000 (22 frammenti) | 13/13 | 0,702 -> 0,815 | 18/22 -> 22/22 | solo stimati: mediana 0,613 -> 0,841 |
| DPiu intera, prompt "una regione per riga" (37) | 13/13 | 0,553 -> 0,787 | 20/37 -> 24/37 | solo stimati: 9/13 -> 13/13; assoc. errate invariate (4, sono Detected) |
| DPiu bozza attuale, regione errata (36) | 0/12 (rifiutato) | 0,102 -> 0,102 | 11/36 -> 11/36 | nessun peggioramento: il controllo di coerenza rifiuta |
| R1 bar (22) | 7/9 | 0,815 -> 0,865 | 18/22 -> 20/22 | il gruppo da 2 righe ha 4 bande e viene rifiutato; nessuna riga peggiora (per riga verificato) |
| R3 ipermercato (30) | 0/0 | 0,828 -> 0,828 | 29/30 -> 29/30 | nessuna riga stimata, invariato |

Nel prototipo di fase 1 R1 peggiorava (18 -> 17) perche' agganciava senza controlli; con il controllo di coerenza no. La fusione delle bande spezzate e' stata necessaria: senza, il caso corretto (ritaglio alto) veniva rifiutato per 17 bande su 13 righe (righe sbiadite a doppio picco). Tempo di Refine nel probe: 50-180 ms per immagine (primo giro con JIT).

Criteri: refiner coerente/non coerente PASS (test sintetici); UI lint/typecheck/build PASS (non verificata a schermo, nessun test frontend esistente); resolver v3 PASS; replay live PASS; ricalcolo budget NOT DONE per vincolo di ownership (vedi Rischi).

## Modifiche

- `Extraction/ReceiptBoxRefiner.cs`: implementazione (sopra). Nessuna nuova dipendenza.
- `Ai/Schemas/product-resolve-v3.json` (nuovo; v2 byte-identico e non selezionato da nessun codice; un test ne verifica lo SHA-256): `lineId`, `candidateProductId`, `candidateFormatId` = stringhe 1..64 senza `pattern`; `reason` <= 240, `uncertainty` <= 160, `evidenceRefs` <= 8 elementi; stessi 10 campi e stessi nomi di `AiProductDecision` (AiTypes.cs non toccato).
- `Ai/AiContracts.cs` (solo blocco Products): `product-resolve-v3`, istruzioni con ID brevi, "reason al massimo 12 parole", "uncertainty al massimo 8 parole o null".
- `Resolution/ProductResolver.cs`: riferimenti locali per richiesta: righe `R1..Rn`, prodotti `P1..` e formati `F1..` unici nella richiesta, mappati lato server sui GUID reali (righe del prompt `P|P1|nome`, `F|F1|P1|formato`; nessun GUID nel prompt). Un riferimento inventato o non presente nella shortlist della riga diventa `InvalidCandidate` solo per quella riga (il vincolo "formato appartiene al prodotto della riga" resta). Tetto di 200 ID candidati per richiesta (limite dell'harness) incluso nella riduzione della shortlist. Prompt `product-resolve-it-2`. Curatela invariata: un candidato resta `AIProposal` con `NeedsReview`, nessuna scrittura nel catalogo, alias d'insegna e shortlist globale invariati.
- `Resolution/ProductResolverOptions.cs` (nuovo): sezione `Resolution:Product:BatchSize`, default 10, validata 1..20. `ProductResolver` e `ReceiptResolutionStage` la leggono da `IConfiguration` (parametro opzionale, nessuna modifica a `DependencyInjection.cs`). Il classificatore resta a 20 (`MerchandiseClassifier.MaxBatch`).
- `Ai/AiHarness.cs`: la verifica dei riferimenti al soggetto e' per elemento: gli elementi con ID non offerto sono scartati e contati (log `discarded items N`, solo conteggio); lo schema resta strict; se TUTTI gli elementi sono scartati l'esito e' `InvalidOutputReference`. Vale anche per `AiMerchandiseClassification` (stessa funzione; test esistenti invariati e verdi).
- `Resolution/ReceiptResolutionStage.cs` / `ReceiptResolutionTypes.cs`: `ResolverState` persiste il codice di scarto del resolver: `Unknown:InvalidCandidate`, `Unknown:MissingDecision`, `Unknown:DuplicateDecision`, `Unknown:ProposalWithoutName` ecc. (prima solo `Unknown`). Campo e JSON esistenti, nessun campo nuovo, nessuna migrazione.
- Frontend: `receipt-evidence.ts/.html`, `receipts.css`.
- Test: nuovo `ReceiptBoxRefinerTests.cs` (10 metodi di test: coerente con IoU alto, x dall'inchiostro, regione spostata di +-0,08 invariata, meno/piu' righe che bande invariate, spostamento 0,2 passo accettato e 0,7 rifiutato, bande fuse invariate, Detected/null intatti e gruppi indipendenti, nulla da fare/immagine non decodificabile, immagine oltre 2400 px); `ProductResolverTests` riscritto sugli ID brevi (+ ID inventato scarta solo l'elemento e viene registrato, lotto da 10/11, `BatchSize` da opzioni e validazione, prompt senza GUID, GUID come candidato, contratto v3, v2 intatto); `ReceiptResolutionTests` (stato `Unknown:InvalidCandidate`, lotto parziale a 10 righe invece di 20).

## Test ed evidenze

| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| `run-tests.ps1 -Name x2c` (suite completa) | container SDK 10.0.404 + PostgreSQL 18.7 | 0 | PASS 359/359 (baseline 335) | log di console |
| `npm run lint`, `npm run typecheck`, `npm run build` in `src/frontend` | Node host | 0, 0, 0 | PASS | - |
| Probe privato C# (stesso `ReceiptBoxRefiner.cs`) + `C\metrics.mjs` | .NET SDK host 10.0.403 fuori repo | 0 | misure tabella sopra | `C2\refined-*.json`, `C2\m-before-*.json`, `C2\m-after-*.json`, `C2\measure.ps1` |
| Replay live resolver v3, `C2\resolver-replay.mjs` | Qwen3.5-35B-A3B-GGUF, T=0, schema strict, dati SINTETICI | 0 | PASS | `C2\resolver-calls.jsonl` |

Replay live (richiesta come l'adapter .NET: system = istruzioni, user = prompt JSON, `response_format` json_schema strict, thinking disattivato come nel profilo personale):

| Righe | Token in/out | Durata | Esito |
|---|---:|---:|---|
| 6 | 1188 / 766 | 16,7 s | stop, schema valido, 6 Candidate corretti, 0 ID non ammessi |
| 10 (a) | 1752 / 1301 | 22,3 s | stop, valido, 9 Candidate + 1 NewProposal, 9/9 corretti |
| 10 (b) | 1791 / 1273 | 21,5 s | stop, valido, 9 + 1, 9/9 corretti |
| 20 (un solo lotto) | 3133 / 2511 | 42,5 s | stop, valido, 18 + 2, 18/18 corretti |

Circa 128 token di output per riga (v2: ~176 misurati in T33); `reason` al massimo 12 parole. I 4 test su Sparky non cambiano la configurazione. Il replay mostra che v3 e' accettato e ben seguito su righe sintetiche; NON dimostra la causa originale del `InvalidSchema` (ricopiatura del GUID), che qui e' eliminata per costruzione. Non eseguito: verifica in PWA con foto reale e con `boxQuality` in arrivo dall'API (dipende dall'altro agente); test frontend (non esistono nel progetto); foto con EXIF ruotato.

## Blocchi/rischi

- Budget chiamate (`ReceiptExtractionBudget.cs`, NON modificato): con `BatchSize` 10 una chiamata serve 10 righe invece di 20, quindi `ResolutionCalls` (default 4) copre al massimo 40 righe di resolver invece di 80 (e la riserva e' condivisa con il classificatore). Il lotto parziale e' gia' gestito dallo stage (`BudgetExhausted` per il resto). Cambiamento consigliato: portare il default di `ResolutionCalls` a 6 (e `MaxCallsPerJob` resta valido, 6 e' gia' un valore provato nei test) oppure accettare il limite; per scontrini con piu' di 40 righe aperte il resto va in revisione manuale.
- Il refiner dipende da `ReceiptLayoutReader` (altro agente) che marchi `Estimated` le righe di una regione multi-riga con la stessa x/larghezza/altezza di quota e y consecutive: e' il modo con cui ricostruisce la regione. Se dopo la fusione dei tile le coordinate non fossero piu' normalizzate al tile, il refiner va chiamato PRIMA della conversione (come da PHASE2.md). Con quote che non combaciano (tolleranza 0,0005) il gruppo non si forma e le righe restano `Estimated`: fallimento sicuro.
- Il refiner e' tarato su 3 foto: bande molto sbiadite o testo molto rotato possono dare 0 raffinamenti (nessun danno). Soglie in costanti nominate in cima al file.
- `ResolverState` con suffisso `:Code` e' una variazione di stringa: i consumer che confrontano `== "Unknown"` (nessuno nel repo; il frontend lo legge solo come testo) vanno aggiornati.
- Il filtro per elemento dell'harness cambia anche il comportamento di `MerchandiseClassifier` (un elemento con ID inventato non fallisce piu' tutto il lotto; con tutti gli elementi inventati fallisce come prima).
- Nessun file del tuo elenco "non toccare" modificato. Ownership liberata. `DependencyInjection.cs` non toccato.

## Ripresa

Prossimo passo: il coordinatore integra il branch con i rami A2/B2; verifica live in PWA che `boxQuality` arrivi dall'API (campo `ReceiptFieldEvidence.BoxQuality`) e che il refiner sia chiamato sul JPEG del tile prima del riporto al segmento; decide `ResolutionCalls`. Strumenti privati di misura in `pipeline-20261201\C2\` (non committati). Non rifare: misure IoU, replay del resolver, verifica del rendering (fedele a 0,02 px). Checklist: diff reviewed, tests recorded, secrets excluded, handoff persisted, coordinator notified. Il coordinatore aggiorna board/LATEST; subagente non li modifica.
