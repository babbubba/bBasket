# Regressione ReceiptExtractor dopo il passaggio a OpenRouter — rapporto di analisi

Data: 2026-12-07. Solo analisi: nessuna modifica a codice, prompt, contratti, configurazione AI o deploy; nessuna nuova chiamata AI a pagamento. Il documento contiene solo codici, conteggi e riferimenti al codice: nessun testo dello scontrino, nessun output del modello, nessun endpoint privato. Le evidenze grezze (righe del ledger, job, revisioni, segmenti, bozze, log API) sono conservate fuori Git, in una cartella privata su bStation (`~/.local/share/bbasket/evidence/20261207-or-extractor-regression`, permessi 700/600).

## 1. Executive summary

Lo scontrino non è stato letto male: **non è stato letto affatto**. Il ReceiptExtractor su OpenRouter (`qwen/qwen3.8-flash`) ha speso tutti i 4096 token di output del contratto in ragionamento nascosto (`reasoning_tokens` = `output_tokens` = 4096). Si è fermato con `finish_reason=length` senza emettere contenuto. Il codice ha riconosciuto correttamente il troncamento (`Truncated`), quindi niente righe inventate o importi sbagliati: la bozza è rimasta vuota.

**Causa radice confermata:** il modello ragiona di default (`reasoning.default_enabled=true` nel catalogo OpenRouter). L'adapter OpenRouter non invia il parametro `reasoning`, mentre l'adapter Sparky spegne sempre il thinking (`enable_thinking=false`). Il cambio di modello ha quindi cambiato anche la modalità di generazione senza che nulla lo segnalasse: né il catalogo, né il probe, né il pannello.

**Difetto applicativo che rende il risultato «disastroso» agli occhi dell'utente:** un'estrazione fallita con zero righe arriva alla normale schermata di revisione (`NeedsReview`). Non c'è uno stato «estrazione fallita», l'errore è il generico `StageFailed`, `Truncated` non ha traduzione e `IncompleteCoverage` non viene mostrato.

Il modello in sé non è stato valutato. Non sappiamo ancora quanto valga sul contratto con il ragionamento spento.

## 2. Configurazione AI effettiva del job

Job `73dd8c7a…` (Extraction), scontrino `988a6c03…`, revisione AI **6** fissata sul job (`configuration_version`), creata il 2026-12-07 01:21:30 UTC.

| Specialista | Provider | Modello | Contratto | Output strutturato |
|---|---|---|---|---|
| ReceiptTranscriber | Sparky | LFM2.5-VL-3B-GGUF | receipt-layout-v1 | no |
| **ReceiptExtractor** | **OpenRouter** | **qwen/qwen3.8-flash** | receipt-interpret-v5 | sì (json_schema strict) |
| ProductResolver | Sparky | Qwen3.5-35B-A3B-GGUF | product-resolve-v4 | sì |
| MerchandiseClassifier | Sparky | Qwen3.5-35B-A3B-GGUF | merchandise-classify-v2 | sì |
| NutritionExtractor | Sparky | Qwen3.5-35B-A3B-GGUF | nutrition-extract-v2 | sì |

Rispetto alla revisione 5 (baseline) cambia **solo** il ReceiptExtractor. Policy dati OpenRouter in vigore: **permissiva** (`data_collection: allow`, `zdr: false`), scelta dall'amministratore. Il testo trascritto dello scontrino è quindi arrivato a un endpoint (Alibaba) che può conservarlo.

Ambiente: immagine API `sha256:ce3b7a4c…` (`bbasket-api:local` = `baseline-20261207`), `dev` `75ab4f0`, stack Portainer `bbasket_dev`. Codice identico a quello della baseline.

## 3. Differenze rispetto alla baseline

- **Stessa foto:** sha256 dell'immagine identico tra i due scontrini.
- **Stessa build, stessi contratti.** Cambia solo modello e provider dell'extractor.
- **Scontrino baseline:** annullato dall'utente prima della prova («Voided», motivo registrato). Le sue 9 righe restano nella bozza annullata e nel backup.

## 4. Timeline delle chiamate AI

| # | Ora UTC | Specialista | Provider / modello | Token in/out (reasoning) | Finish | Esito | Latenza | Costo |
|---|---|---|---|---|---|---|---|---|
| Baseline | 00:28:49 | Transcriber | Sparky LFM | 1452 / 458 | — | Succeeded/Validated | 7,3 s | n/a |
| Baseline | 00:28:57 | Transcriber | Sparky LFM | 1452 / 651 | — | Succeeded/Validated | 9,1 s | n/a |
| Baseline | 00:29:06 | Extractor | Sparky Qwen3.5 | 2447 / 2106 | — | Succeeded/Validated | 38,8 s | n/a |
| Baseline | 00:29:45 | Resolver | Sparky Qwen3.5 | 899 / 881 | — | Succeeded/Validated | 14,4 s | n/a |
| Baseline | 00:29:59 | Classifier | Sparky Qwen3.5 | 1405 / 345 | — | Succeeded/Validated | 6,3 s | n/a |
| Job | 01:22:50 | Transcriber | Sparky LFM | 1452 / 458 | — | Succeeded/Validated | 7,3 s | n/a |
| Job | 01:22:58 | Transcriber | Sparky LFM | 1452 / 651 | — | Succeeded/Validated | 9,1 s | n/a |
| Job | 01:23:07 | **Extractor** | **OpenRouter qwen3.8-flash (upstream Alibaba)** | 2485 / **4096 (4096)** | **length** | **Failed/Truncated** | 41,2 s | 0,0023 USD |

Dopo l'extractor non ci sono altre chiamate (resolver e classifier non hanno input). Nessun retry, nessun fallback: `Truncated` non è transitorio e `allow_fallbacks=false`. Il modello effettivo coincide con quello richiesto. Log API: `ReceiptExtractor OpenRouter Truncated … output 0 bytes; tokens 2485/4096`.

**Dati non disponibili.** System e user prompt inviati, risposta grezza del provider e testo della trascrizione non sono stati conservati. La cattura diagnostica (`Diagnostics:ReceiptExtraction:Enabled`) è opt-in da deploy ed è spenta nello stack demo, quindi `processing.receipt_extraction_diagnostics` è vuota. Del body inviato conosciamo la forma dal codice (`OpenRouterProvider.BuildBody`), non i byte effettivi.

## 5. Confronto riga per riga

| Aspetto | Baseline (Sparky) | Job (OpenRouter) |
|---|---|---|
| Righe estratte | 9 | **0** (tutte mancanti) |
| Esercente, data, totale | presenti | assenti |
| Righe inventate, duplicate, importi errati, sconti doppi | n/a | nessuno (nessun contenuto) |
| Avvisi | normali anomalie di revisione | `Truncated`, `IncompleteCoverage` |
| Stato bozza / job | Succeeded, revisionata | **NeedsReview** / **Failed (StageFailed)** |

Non serve confrontare con la foto originale come verità di riferimento: nessun dato è stato estratto, quindi non c'è nulla di errato da misurare. Secondo l'utente, la baseline richiedeva solo i prezzi di una riga, illeggibili.

## 6. Primo punto di divergenza

**ReceiptExtractor, chiamata #3 del job.** La trascrizione LFM ha prodotto gli stessi conteggi di token in entrambe le esecuzioni (458 e 651), quindi è quasi certamente identica (vedi §8). La divergenza nasce nel provider: la risposta OpenRouter non contiene testo visibile.

## 7. Root cause confermate

| # | Criticità | Severità | Evidenza | Componente |
|---|---|---|---|---|
| RC1 | Il ragionamento del modello consuma tutto `max_tokens`; nessun controllo `reasoning` lato OpenRouter | **Critica** | Ledger: `reasoning_tokens=output_tokens=4096`, `finish=length`. Catalogo: `reasoning.default_enabled=true`, `mandatory=false`. `OpenRouterProvider.cs:121-152` non imposta `reasoning`. `DisableThinkingHandler` (`AiProviders.cs:128-143`) vale solo per Sparky. Docs OpenRouter: «max tokens covers reasoning tokens and visible output together on most providers». | Adapter OpenRouter |
| RC2 | Nessuna guardia di compatibilità per i modelli a ragionamento | Alta | `OpenRouterCompatibility.Evaluate` (`OpenRouterCatalog.cs:80-96`) controlla scadenza, modalità, contesto e structured outputs. Non controlla `reasoning` né il budget di output del contratto. Il probe usa 512 token e uno schema banale (`AiModelProbe.cs:35`), quindi quasi certamente è passato. | Catalogo / pannello Admin AI |
| RC3 | Un'estrazione fallita a zero righe viene presentata come bozza ordinaria | Alta | `ProcessingJobStore.cs:375`: la bozza diventa `Failed` solo se `!review`, ma lo stage passa `review: result.Extraction is not null` (righe 180, 208, 212). Il mapper applica comunque un'estrazione vuota. Errore del job: `StageFailed` generico. Frontend: `Truncated` senza etichetta (fallback «Verifica da fare: confronta la bozza con la foto.»), `IncompleteCoverage` filtrato (`receipt-detail.ts:252-253`), nessuno stato di pagina dedicato. | Pipeline (ProcessingJobStore), PWA (receipt-detail) |

Funziona correttamente: troncamento riconosciuto e mai trattato come completo, nessun fallback silenzioso, revisione AI fissata per tutto il job, nessun dato confermato sovrascritto.

## 8. Ipotesi non ancora confermate

- **Trascrizione identica.** Uguali i conteggi di token, ma il testo non è conservato.
- **L'endpoint Alibaba rispetta `reasoning.enabled=false` con `require_parameters` e structured outputs strict.** Il catalogo dichiara il supporto; il comportamento reale non è provato.
- **Qualità di `qwen3.8-flash` sul contratto v5 a ragionamento spento** (aderenza allo schema, riferimenti ai frammenti, importi): ignota.
- **Conferma di una bozza vuota.** Non è verificato se si possa confermare con l'attestazione di copertura: dipende dal calcolo di `computedDue` con zero righe.
- **Schermata live.** Non verificata nel browser: nessun login senza credenziali, analisi fatta sul codice.

## 9. Difetti architetturali o applicativi emersi

1. **Mancanza di parità tra provider sulla modalità di generazione.** Il ragionamento è un parametro implicito del modello, non una scelta registrata nella revisione AI. Lo stesso modello può comportarsi in modo diverso a seconda del provider e dell'endpoint (`sort: price` sceglie il più economico).
2. **Gate di qualità indipendenti dal modello insufficienti.** «Zero righe» o «nessun segmento letto» sono trattati come anomalie di revisione, non come estrazione fallita.
3. **Esperimenti non misurabili.** Senza la diagnostica attiva, input e output non sono riproducibili. Il ledger non registra `max_tokens` richiesto né il parametro `reasoning` inviato.
4. **Rielaborazione cieca.** «Rielabora immagini» non mostra quale revisione AI verrà usata. A configurazione invariata, il retry ripeterebbe lo stesso fallimento.

## 10. Proposte di correzione (in ordine di priorità)

| P | Intervento | Severità | Effort |
|---|---|---|---|
| 1 | **Controllo del ragionamento per specialista nel pin** (`Off` / `Bounded(n)` / default del provider), scelto da allowlist server-side e registrato nella revisione AI. L'adapter OpenRouter invia `reasoning: {enabled: false}`, oppure `{max_tokens: n}` quando il catalogo dice `mandatory=true`; in quel caso il budget di output del contratto va alzato. Default per gli specialisti con schema: `Off`, in parità con Sparky. Test: body serializzato per i tre casi, `require_parameters` invariato. | Critica | M |
| 2 | **Catalogo e pannello:** leggere `reasoning{mandatory, default_enabled, supports_max_tokens}`, avvisare nella selezione («modello a ragionamento attivo di default») e bloccare se `mandatory` e il budget del contratto non basta. Il probe va eseguito con il budget di output del contratto e deve riportare `reasoning_tokens`. | Alta | S + M |
| 3 | **Stato «Estrazione fallita»:** se nessun segmento è stato letto, la bozza va in `Failed` (non `NeedsReview`). Errori specifici al posto di `StageFailed`: `ExtractionTruncated`, `TruncatedByReasoning` quando `reasoning_tokens == output_tokens`, `ProviderFailure`. Traduzioni italiane. Banner di pagina «L'AI non ha estratto nulla» con le azioni Riprova e Compila a mano. Gate `NoLinesExtracted`: una bozza a zero righe non si conferma con la sola attestazione. | Alta | M |
| 4 | **Telemetria nel ledger:** `max_tokens_requested`, `reasoning_param`, token visibili. Diagnostica estrazione attiva negli stack demo con ritenzione breve (72 h), così ogni prova è riproducibile. | Media | S (config) + M (ledger) |
| 5 | **Rielaborazione:** mostrare la revisione AI che verrà usata e avvisare se coincide con quella del tentativo fallito. | Bassa | S |
| 6 | **Privacy:** ricordare nel pannello che con la policy permissiva il testo degli scontrini può essere conservato dal provider. Per le prove con scontrini reali valutare la policy protetta: Alibaba potrebbe non essere conforme a ZDR, e allora il risultato sarebbe `NoCompliantEndpoint`. | Media | S |

**Alternativa senza codice (decisione dell'utente):** per l'extractor su OpenRouter scegliere un modello **senza** ragionamento e con structured outputs. Candidati dal catalogo, non validati sul contratto v5:

| Modello | Prezzo input / output per M token | Note |
|---|---|---|
| `qwen/qwen3-30b-a3b-instruct-2507` | 0,10 / 0,30 USD | Famiglia più vicina a Qwen3.5-35B-A3B |
| `openai/gpt-4.1-nano` | 0,10 / 0,40 USD | Aderenza allo schema |
| `mistralai/mistral-small-3.2-24b-instruct` | 0,075 / 0,20 USD | Max 16k di completamento |

`qwen3.8-flash` resta valutabile solo dopo P1.

## 11. Prossima prova controllata (minima e discriminante)

Gli input originali dell'extractor non sono stati conservati, quindi non si possono riusare tali e quali. Proposta:

1. Attivare `Diagnostics__ReceiptExtraction__Enabled=true` nello stack demo (in `ai.env`, ritenzione 72 h). Richiede un riavvio, nessuna modifica al codice.
2. Implementare P1 con il default `Off` per l'extractor, con test.
3. Una sola rielaborazione dello stesso scontrino con la revisione 6 invariata: una chiamata OpenRouter, circa 0,002 USD, gli altri specialisti su Sparky.
   - **Ipotesi confermata:** `finish=stop`, `reasoning_tokens≈0`, output intorno a 2000 token, esito `Validated`. A quel punto si confronta riga per riga con la baseline.
   - **Troncamento persistente:** l'endpoint ignora la disattivazione. Si riprova con `reasoning.max_tokens` limitato e budget più alto, oppure si cambia modello.

Variante più economica, prima del passo 2: una singola chiamata diretta con un testo **sintetico** di dimensione simile, con e senza `reasoning: {enabled: false}`. Costa meno di 0,01 USD e conferma che l'endpoint rispetta il parametro, senza dati reali.

## 12. Telemetria per le prossime sperimentazioni

- Diagnostica estrazione attiva per job: input dello stage, risposta grezza, artefatto per chiamata.
- Nel ledger: `max_tokens_requested`, `reasoning_param`, `visible_output_tokens` ed endpoint/provider upstream scelto.
- Esito `TruncatedByReasoning` distinto da `Truncated`.
- Confronto automatico tra due job sullo stesso sha256 di immagine (righe, totale, copertura), da usare come report di regressione tra revisioni AI.
