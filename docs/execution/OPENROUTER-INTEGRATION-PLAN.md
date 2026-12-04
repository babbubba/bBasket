# bBasket — Integrazione OpenRouter e monitoraggio consumi AI

**Versione:** 1.1 — piano revisionato sul codice effettivo  
**Data:** 1 dicembre 2026  
**Repository:** [babbubba/bBasket](https://github.com/babbubba/bBasket)  
**Baseline verificata:** [`62b97ba54097a55141367e89eeccc99fae12654c`](https://github.com/babbubba/bBasket/commit/62b97ba54097a55141367e89eeccc99fae12654c), branch `dev`. Rispetto a `3f72c36`, il confronto GitHub mostra un solo commit e la sola modifica di `docs/handoffs/LATEST.md`.  
**Stato:** proposta implementativa, non codice implementato; nessun test eseguito in questa analisi, nessuna chiamata a pagamento, nessuna modifica a GitHub o all'istanza personale.  
**Scope:** estensione incrementale della Slice 01, senza sostituire né riscrivere il motore AI esistente.

## 1. Obiettivi e decisioni

1. Mantenere llama.cpp/Sparky pienamente funzionante, con le configurazioni, i modelli, gli endpoint privati e i job esistenti. Mantenere Fake per sviluppo e CI.
2. Aggiungere OpenRouter come provider opzionale. Una volta configurata una normale API key dedicata, il pannello admin deve poter selezionare **provider e modello per ciascuno dei cinque specialisti**, anche in configurazioni miste (es. trascrizione su Sparky, interpretazione su OpenRouter). Nessun passaggio automatico al cloud.
3. Discovery dinamica del catalogo OpenRouter, ricerca, filtro per input/output, prezzi, contesto e compatibilità di contratto. Nessuna lista di model ID codificata in applicazione. Non richiedere un redeploy al cambio modello.
4. Contabilizzazione persistente delle singole invocazioni e dashboard locale di costi, token e latenza, aggregabili per intervallo, modello, provider e specialista. Costi effettivamente restituiti da OpenRouter, non ricostruiti dal prezzo corrente.
5. Minimizzare costi, chiamate e rischi: preservare lookup degli alias, batch, limiti di input/output, budget di chiamate, deadline, validazione deterministica e checkpoint. Non introdurre microservizi, broker, nuovi database, agenti autonomi o un sistema di fatturazione utenti.

**Decisioni tecniche proposte:** routing per singolo specialista (più flessibile di un interruttore globale); chiave server-side via secret file, coerente con le istruzioni attuali; applicazione del modello ai nuovi job soltanto; OpenRouter disattivato di default; policy cloud esplicita, fail closed; costo in USD e persistenza `decimal`; dashboard globale riservata all'amministratore AI, senza accesso implicito ai contenuti personali. Budget monetario locale opzionale, limite della chiave OpenRouter come controllo upstream. Queste sono scelte del piano, non funzionalità già approvate/implementate nel repository. L'inserimento della chiave via UI non è richiesto esplicitamente e non viene introdotto per non contraddire il vincolo esistente «no credential editing». La configurazione della chiave rimane un'operazione amministrativa server-side documentata; l'UI mostra solo lo stato.

## 2. Revisione del piano iniziale contro il codice

Il piano iniziale (v1.0 logica) prevedeva adapter OpenRouter, discovery, selezione, registrazione usage e dashboard. L'ispezione del branch `dev` richiede le seguenti correzioni vincolanti; il piano operativo dei capitoli successivi le incorpora tutte.

| Evidenza del codice | Conseguenza per il piano v1.1 |
|---|---|
| `AiTypes.cs`: `AiProviderKind { Fake, Sparky }`, `AiModelPin` contiene già provider, alias, ID server, structured output e versione. | Estendere il tipo con `OpenRouter`; usare il pin esistente e aggiungere metadata compatibili solo se necessari. Non creare un secondo harness. |
| `AiDeployment.cs`: `Ai:Mode` ammette solo `Fake`/`Sparky`; un endpoint, una chiave e una allowlist. | Separare modalità legacy/default da disponibilità dei provider; preservare i vecchi profili senza interventi manuali. Trasporto cloud distinto da quello privato. |
| `AiRegistration.cs`: `AiProviderRouter.Kind`, `.Models`, `.DiscoverAvailableAsync` sono globali; `InvokeAsync` gestisce Fake e valida esclusivamente pin Sparky. | Registro multiprovider, discovery per provider, dispatch per `request.Pin.Provider`. Mai route in funzione di un'impostazione globale mutabile o fallback implicito. |
| `AiConfigurationStore.cs`: `SaveAsync` scarta i pin degli altri provider; `PinCurrentAsync` richiede che tutti i necessari appartengano a `providers.Kind`. | Eliminare entrambi i vincoli mono-provider; mantenere snapshot immutabili, lock PostgreSQL, verifica grant/security stamp e optimistic concurrency. Conservare tutti gli altri specialisti. |
| `ResolvePinAsync` aggiorna oggi la versione del contratto al valore corrente di `AiContracts.VersionFor`. | Non confondere snapshot del modello con immutabilità del prompt: preservare compatibilità legacy e introdurre versione esplicita dell'adapter di trascrizione cloud se differente. Non reinterpretare checkpoint con un formato diverso. |
| `AiConfigurationEndpoints.cs`: PUT riceve solo `model` (max 64 caratteri); `ModelDto` contiene provider, specialisti, vision verificata, structured output. | Estendere richiesta e DTO con provider, lunghezze compatibili con slug OpenRouter, informazioni tariffarie/capability/stato. Non allentare la regex della allowlist Sparky. Conservare `If-Match`/ETag, status 412/403 e gestione errori. |
| `ai-admin.ts/html`: draft e identità opzioni basati solo sulla stringa del modello; caricamento `Promise.all` fallisce se discovery non disponibile. | Chiave composta provider+model, due selettori o controllo equivalente, gestione indipendente degli errori per provider, ricerca e prezzi. Il provider locale resta utilizzabile se OpenRouter è offline. |
| `AiContracts.cs`: `ReceiptTranscriber` è plain text `receipt-layout-v1`, parser `ReceiptLayoutReader`, formato nativo LFM e tabelle OTSL. | Vision non significa compatibilità. Aggiungere verifica del contratto e, se necessario, adapter layout generalista; non sostituire LFM con un qualsiasi VLM senza prova. |
| `AiContracts.RequiresVision` richiede immagine solo per `ReceiptTranscriber` e `NutritionExtractor`; gli altri tre sono testuali. | Filtrare correttamente le cinque fasi; i modelli multimodali con testo sono ammissibili anche per fasi testuali. |
| `AiProviders.cs`: SDK/bridge espone `InputTokenCount` e `OutputTokenCount`, ma `AiProviderResult` non ha cost, ID generazione o provider effettivo. Errori/troncature perdono usage. | DTO di metering indipendente da successo/fallimento; acquisire `usage.cost` prima della validazione. Non affidarsi al solo `UsageDetails` standard. |
| `AiHarness.cs`: `RunForJobAsync`, `RunReservedAsync` (nutrizione) e `RunAsync`; riserva chiamata, invoca, valida e logga. Nessun ledger monetario nel percorso ispezionato. | Metering centralizzato, incluso nutrizione e probe amministrativi; registrazione durevole prima della chiamata e consuntivo anche se output respinto. Non duplicare il budget di chiamate. |
| `ProcessingJobStore.ReserveCallAsync`: prenotazione durevole con generation fence; `ReceiptExtractionBudget`: default 30 chiamate max, riserva risoluzione 6. | Riutilizzare quote e retry. Un limite monetario è un controllo separato. Non aumentare budget o concorrenza per integrare OpenRouter. |
| `ReceiptExtractorStage.cs`: per tile chiama layout e poi interpretazione, conservando geometria. | L'adapter deve rispettare `AiReceiptLayout`, ruoli/celle/coordinate; no modifica a fusione tile, ledger o interpretazione per riferimenti. |
| `NutritionPhotos.cs`: pin separato di `NutritionExtractor`; `RunReservedAsync` ha confine diverso dai job scontrino. | Usare contesto di esecuzione tipizzato (receipt/nutrition/probe), non assumere che ogni correlazione sia FK verso `processing.jobs`. |
| `Program.cs`, compose locale/release e `deploy/release/README.md`: `AddAiHarness`, key-per-file, secret `Ai__Sparky__ApiKey`. | Estendere configurazione e deploy con secret distinto OpenRouter, mantenendo installazione e upgrade precedenti, anche senza key cloud. |
| `AGENTS.md` e spec 05: no cloud automatico, no editing di secret/URL, capability verificata, grant admin AI distinto da curatore. | ADR esplicito per cloud opt-in, no SSRF o perdita isolamento; le specifiche storiche vanno aggiornate, non aggirate. |

**Esito:** piano fattibile e incrementale, ma una semplice aggiunta di `Ai:Mode=OpenRouter` non soddisfa i requisiti. Il rischio principale è la qualità/compatibilità del trascrittore, seguito dalla corretta contabilizzazione di timeout, retry e output non validi.

## 3. Architettura target

```mermaid
flowchart TD
  A[Admin AI: provider + modello per specialista] --> B[AiConfigurationStore: revisioni e pin]
  C[Job scontrino / nutrizione] --> D[AiHarness esistente]
  B --> D
  D --> E[Reserve call + policy cloud + metering]
  E --> F[AiProviderRouter per pin.Provider]
  F --> G[Sparky / llama.cpp: endpoint privato]
  F --> H[OpenRouter: HTTPS fisso]
  F --> I[Fake: test]
  G --> J[Esito provider + usage]
  H --> J
  I --> J
  J --> K[Ledger consumi PostgreSQL]
  J --> L[Parser / schema / validatori esistenti]
  K --> M[API admin: aggregazioni e dettaglio]
  M --> N[Dashboard Angular]
```

### 3.1 Provider e configurazione

- Mantenere `AiProviderKind.Sparky` per compatibilità con JSON persistito, API e configurazioni; etichetta UI «llama.cpp (Sparky)». Aggiungere `OpenRouter` senza rinominare i valori esistenti.
- `Ai:Mode=Fake/Sparky` continua a funzionare esattamente come oggi se OpenRouter non è abilitato. Proposta `Ai:OpenRouter:Enabled` + `Ai:OpenRouter:ApiKey` + policy di sicurezza e budget, senza URL modificabile (superato da ADR-34: URL, abilitazione e chiave sono ora modificabili dal pannello admin, con deploy come valore di partenza). Per installazioni solo cloud supportare anche `Ai:Mode=OpenRouter` o un equivalente esplicito documentato; nessun fallback a Fake in produzione. Se entrambi sono configurati, entrambi sono disponibili. Non rendere obbligatorio configurare Sparky per usare solo OpenRouter.
- Registrare istanze/provider con discovery e invocazione separate; riutilizzare `OpenAiCompatibleProvider` invariato per Sparky, `FakeAiProvider` per CI. Aggiungere `OpenRouterProvider` e `OpenRouterCatalog` nello stesso namespace `Infrastructure.Ai` (nomi proposti).
- Trasporto OpenRouter: base fissa `https://openrouter.ai/api/v1`, TLS verificato, no redirect, nessun URL immesso dall'utente (superato da ADR-34: URL da pannello solo su host consentiti, verificati alla connessione), no proxy implicito non autorizzato, timeout e response size limit; non riusare `ConnectPrivateAsync` o `DisableThinkingHandler` (chat template llama.cpp). Nessuna condivisione delle credenziali fra provider. Nessun accesso alla rete da frontend. Richieste immagini base64 da derivati locali, niente hosting pubblico.
- Spike: verificare se OpenAI .NET SDK/Microsoft.Extensions.AI permette di leggere il body originale e inviare i campi OpenRouter senza perdita (usage, routing, reasoning, generation ID). Preferire SDK esistente se sufficiente; altrimenti adapter HTTP tipizzato con `System.Net.Http.Json`/`System.Text.Json`, isolato dietro `IAiProvider`. Non aggiungere una dipendenza AI framework solo per un endpoint. Documentare esito spike nell'ADR.
- Un unico POST inferenza per chiamata riservata; niente retry del client SDK/HTTP. `GET` discovery e riconciliazione possono avere retry bounded separato, non sono inferenze. Provider routing OpenRouter può scegliere endpoint dello stesso modello sotto la policy fissata; non passare `models`, auto-router, preset mutabili o fallback a modelli diversi. Verificare ID richiesto vs ID restituito con mapping canonico documentato (incluse varianti free): una discrepanza non autorizzata scarta l'output, non il costo.

### 3.2 Discovery e filtri

`GET /api/v1/models` tramite backend con autenticazione della chiave dedicata. Leggere `id`, `name`, `architecture.input_modalities`, `output_modalities`, `supported_parameters`, `context_length`, `top_provider.max_completion_tokens` se presente, `pricing` (stringhe decimali), eventuali dati di dismissione. Facoltativamente interrogare `GET /models/{author}/{slug}/endpoints` per il modello selezionato quando serve verificare endpoint e prezzi. Non assumere che tutti gli endpoint del modello abbiano le stesse capability o la stessa tariffa.

| Specialista | Input richiesto | Output | Compatibilità aggiuntiva |
|---|---|---|---|
| ReceiptTranscriber | image + text | text | `receipt-layout-v1` o adapter layout validato |
| ReceiptExtractor | text | text | `receipt-interpret-v5`: schema JSON e riferimenti |
| ProductResolver | text | text | `product-resolve-v3`: schema e ID brevi |
| MerchandiseClassifier | text | text | `merchandise-classify-v2`: schema JSON |
| NutritionExtractor | image + text | text | `nutrition-extract-v2`: schema JSON, fino a 3 foto |

- Mostrare **tutti** i modelli con le modalità appropriate, distinguendo «compatibile verificato», «dichiarato dal catalogo / da verificare», «non compatibile» con motivo. Non nascondere i modelli solo perché privi di structured outputs: per gli specialisti JSON possono usare `json_object` quando dichiarato, o prompt JSON plain text con validazione locale, purché il probe dimostri conformità. Mai promuovere automaticamente un modello solo perché ha input `image`.
- Capacità `structured_outputs`/`response_format` determinano il formato da inviare, ma la prova verifica lo schema effettivo. `require_parameters: true` sulle richieste OpenRouter; non inviare parametri non supportati (temperature, reasoning, ecc.). Output limits e context minimi devono coprire contratto, prompt e input reale; non troncare silenziosamente. Se il formato testo del modello non è adatto, non attivarlo per quello specialista.
- Prezzi per 1M token input/output, eventuali tariffe immagine/request/cache se esposte, indicatore free (solo se prezzi noti e zero per la richiesta pertinente), ordinamento costo stimato con profilo input/output per specialista, ricerca slug/nome, filtri free/vision/structured. Prezzo indicativo, timestamp e valuta; dato mancante ≠ zero. Escludere meta-router dinamici, embedding, audio-only, output non testuale e ID non validi dalle scelte attivabili.
- Cache in memoria per provider con TTL suggerito 15 min, refresh manuale rate-limited e ultimo aggiornamento visibile. Su errore, mostrare cache stale e preservare configurazione attiva; non abilitare nuove selezioni stale non verificate. Nessun refresh catalogo per ogni invocazione. Verificare modello con la chiave e la policy effettive prima dell'attivazione, non usare catalogo pubblico come autorizzazione assoluta.
- Il probe è manuale e bounded, riutilizza `AiHarness` e fixture sintetiche testuali/immagini, verifica risposta, schema, immagine/coordinate quando richieste. Mostrare stima/costo effettivo e addebitarlo al ledger come `Probe`. Conservare esito, versione contratto/adattatore e policy, timestamp e model ID; invalidare se cambia uno dei fattori rilevanti. Non chiamare in automatico centinaia di modelli, non usare scontrini reali per il probe di configurazione. Il collaudo qualitativo con foto reali è separato e autorizzato.

### 3.3 Trascrizione: il punto critico

LFM2.5-VL-3B risponde oggi con header `image_index=<n> <label> [xmin, ymin, xmax, ymax]`, contenuto e OTSL per le tabelle; `ReceiptLayoutReader.Parse` produce `AiReceiptLayout`. Conservare questo percorso byte-for-byte per Sparky.

1. Provare uno o due VLM OpenRouter economici sul contratto nativo, con 1 tile sintetico e fixture tabellare. Non assumere che LFM sia disponibile nel catalogo; non fissare un modello di default cloud.
2. Se il formato nativo non è sufficientemente affidabile, introdurre un contratto di trascrizione generalista versionato (`receipt-layout-json-v1`, nome proposto) con `lines[]` ordinate, raw text, ruolo (`Text/TableHeader/TableRow`), celle anche vuote, bbox normalizzato 0..1000 o null, stato incomplete. Schema esplicito e limiti di cardinalità/dimensione. Mapping a `AiReceiptLayout`, senza cambiare la pipeline a valle. Le coordinate non osservate sono unknown/estimated, mai dichiarate precise; il refiner continua ad applicarsi dove valido.
3. La scelta del protocollo è parte del pin/revisione, non euristica sul nome del modello. Validazione locale identica nei principi, niente doppia inferenza automatica, niente plugin di riparazione non richiesti. Il contratto alternativo deve essere raggiungibile attraverso l'harness esistente e preservare il budget per tile. Un modello privo di JSON schema nativo può essere attivato soltanto con risposta JSON validata.
4. Smoke comparativo minimo sui campioni X2 già noti: testo stampato, righe/celle, coverage, coordinate, importi, sconti e pagamenti; confrontare con output Sparky. Il confronto non è un benchmark statistico. Non accettare perdite silenziose di righe o numeri: la quadratura da sola non prova completezza. Se non passa, mantenere transcriber locale e rilasciare supporto cloud per gli altri specialisti come incrementale, con gate «trascrizione OpenRouter non accettata» visibile; non dichiarare completato l'intero requisito.

### 3.4 Configurazione versionata e API admin

Riutilizzare `processing.ai_configuration_revisions`, lock e grant `AiConfigurationAdmin`. `AiSelection`/`AiModelPin` già includono provider; estendere solo metadata necessari. Nessun nuovo store concorrente per le selezioni. Per ogni specialista salva `{ provider, model }` e eventuale protocollo ricavato server-side; richieste legacy con solo model continuano a funzionare per la configurazione precedente quando non ambigue, altrimenti errore esplicito.

- `GET /api/v1/admin/ai/providers` — provider enabled/configured/available, stato chiave mascherato, motivo sanitizzato, catalog timestamp; non restituire la chiave, endpoint privato o dettagli HTTP sensibili.
- `GET /api/v1/admin/ai/models?provider=OpenRouter` (o senza filtro) — DTO esteso con id, nome, modalità, capability, prezzi e stato di verifica; discovery indipendente per provider.
- `GET /api/v1/admin/ai/specialists` — selezioni correnti, versione/ETag; `PUT /specialists/{specialist}` con `If-Match`, validazione server-side e preservazione delle altre quattro selezioni. Limite stringa suggerito 256 per slug cloud, character set bounded e appartenenza a catalogo attendibile, allowlist privata immutata.
- `POST /api/v1/admin/ai/models/probe` — body provider/model/specialista, fixture sintetica, anti-CSRF, rate limit e conferma esplicita. Usare configurazione provider e policy server-side, non URL/prompt arbitrari. Stato risultato sanitizzato.
- Snapshot deterministico: tutti i job nuovi leggono configurazione corrente all'accodamento, anche le fasi opzionali. Rimuovere dipendenza da `providers.Kind` nei controlli, ma verificare che ciascun pin richiesto sia abilitato/valido. Non rendere ProductResolver e MerchandiseClassifier obbligatori per il percorso manuale se oggi sono opzionali. Verificare all'esecuzione policy/cloud/abilitazione/chiave senza cambiare pin. Una chiave revocata o modello rimosso produce failure/manual review; nuovo job esplicito per cambiare modello. Non riscrivere revisioni storiche. Verificare snapshot legacy Fake/Sparky, checkpoint e retry in corso; se nuovo formato adapter, nessun cambio a metà job. La rotazione del secret non modifica le selezioni, ma il ledger distingue l'istanza logica della credenziale se utile, senza segreto o hash reversibile.

## 4. Contabilizzazione consumi

### 4.1 Fonte autorevole

L'inferenza non streaming via `POST /chat/completions` restituisce ID generazione, modello, provider quando esposto e `usage` con token/costo. Leggere `usage.cost` come USD addebitati da OpenRouter, inclusi zero espliciti. La documentazione attuale mostra il campo nella risposta; non dipendere da un parametro `usage.include` deprecato/non documentato per il contratto corrente. Usare `GET /generation?id=...` per riconciliazione puntuale quando esiste l'ID e manca/va verificato il costo; verificare mapping esatto dei campi (es. `total_cost`) con fixture e smoke. `GET /key` con la normale chiave per consumi/limite/limite residuo della chiave; non chiamare il limite residuo «credito residuo account». Nessuna management key necessaria per MVP. Niente BYOK nell'MVP; se adottato in futuro distinguere costo addebitato da costi fatturati da terzi.

Estendere `AiProviderResult` con metadata opzionali di metering (`AiUsageMetadata` proposto), preservando costruttori e fixture esistenti. Conservare usage su `Truncated`, model mismatch, tool call inatteso, schema errato e ogni risposta con usage; l'esito di validazione resta separato. Nessun costo calcolato moltiplicando token per il listino attuale: cache, immagini, reasoning, provider e tariffe storiche lo rendono impreciso. Input/output token del provider, senza sommare di nuovo i reasoning tokens già inclusi nell'output o i cached già inclusi nell'input; dettagli nullable e separati. Sparky: token reali se esposti, nessun addebito API (costo monetario non applicabile, non costo energia zero). Fake: escluso dai KPI reali per default.

### 4.2 Ledger PostgreSQL (proposta)

Tabella `processing.ai_usage_calls`, migration additiva con EF Core e `ConfigureAiModels` o configuratore dedicato. Una riga per **tentativo di chiamata**, non per job, non per successo. Nessuna FK unica obbligatoria ai job scontrino: nutrizione/probe hanno identità diverse. Ledger tecnico non è il ledger economico degli scontrini.

| Campo | Tipo/semantica |
|---|---|
| `Id` | uuid, ID interno della singola chiamata |
| `OperationKind`, `OperationId` | receipt job / nutrition capture-job / admin probe; correlazione tipizzata |
| `WorkspaceId` | uuid nullable (probe), assegnato dal contesto fidato, mai dal body arbitrario |
| `Attempt`, `ExecutionGeneration`, `CallOrdinal` | identificatori di esecuzione ove disponibili; retry distinti |
| `ConfigurationRevision`, `ContractVersion`, `Specialist` | pin e fase, versione realmente eseguita |
| `Provider`, `RequestedModel`, `ActualModel`, `UpstreamProvider`, `ExternalGenerationId` | ID richiesti/restituiti distinti, niente prompt |
| `InputTokens`, `OutputTokens`, `TotalTokens`, `ReasoningTokens`, `CachedTokens`, `CacheWriteTokens` | bigint nullable; non inventare valori mancanti |
| `CostUsd` | numeric(28,12) nullable, `decimal` .NET; zero esplicito ammesso |
| `CostStatus` | Pending / Reported / Reconciled / Unknown / NotApplicable |
| `ProviderOutcome`, `ValidationOutcome`, `FinishReason`, `ErrorCode` | enum/codici sanitizzati, distinti dal costo |
| `StartedAt`, `CompletedAt`, `MeteredAt` | timestamptz UTC; latenza in ms |
| `CredentialScopeId` | identificatore logico non segreto, opzionale, utile per riconciliare chiavi ruotate |

- Check constraint cost >= 0 se pertinente al tipo di addebito; nullable per unknown/local. Unique su `(Provider, ExternalGenerationId)` filtrato per non-null (verificare scope generazione), e identità locale di tentativo. Un aggiornamento idempotente non può incrementare il costo due volte. Indici su `(StartedAt)`, `(Provider, ActualModel, StartedAt)`, `(Specialist, StartedAt)`, `(OperationKind, OperationId)`. Evitare indice su contenuto privato: non esiste nel ledger.
- Conservare metadata indipendentemente da cancellazione dello scontrino, con minimizzazione e retention documentata; evitare collegamenti personali superflui, rispettare purge/revoca (rimuovere correlazioni personali se necessario, non duplicare contenuti). Audit e query globali non devono aggirare `WorkspaceScope` per leggere dati privati. Aggregazioni admin su questo ledger tecnico, nessun raw payload. Proporre retention tecnica configurabile; non cancellare automaticamente lo storico costi durante la prima migrazione. Backup e restore includono ledger e configurazione, secret fuori DB.

### 4.3 Confine di registrazione e gestione crash

1. Validare input/pin/policy, riservare la chiamata tramite meccanismo esistente (receipt `ReserveCallAsync`, nutrition callback). Prima del POST, persistere record `Pending` e, se abilitato, prenotazione monetaria locale. Preferire transazione coerente con la riserva ove possibile; se il secondo passo fallisce consumare al più una quota tecnica senza inviare richiesta. Mai inviare cloud se la prenotazione/registrazione non è durevole.
2. Invocare provider, estrarre usage dall'envelope **prima** di interpretare testo e validare contratto; acquisire esito provider e latenza. Aggiornare riga con cost/token/ID anche in caso di risultato rifiutato, cancel dopo ricezione, schema fallito. Aggiornamento finale con timeout DB breve indipendente dal token cancellato del job; se non riesce, record resta pending/unknown, log sanitizzato e riconciliazione. Non ripetere una chiamata AI solo per un errore di persistenza del metering.
3. Timeout/disconnessione/crash dopo dispatch: il provider può aver fatturato. Non segnare zero; mantenere pending/unknown con generazione se nota. Recupero bounded via Quartz esistente (nessuna seconda coda), solo record con ID e autorizzazione alla chiave corrispondente; backoff e max tentativi. Se ID non noto, non promettere riconciliazione esatta per singola chiamata: confronto aggregato per chiave e intervallo, segnalare differenza/contabilità incompleta; nessun costo inventato o attribuito arbitrariamente a un modello. La UI espone conteggio unknown/pending e ultima riconciliazione.
4. Distinguiere `StartedAt` per filtri locali da tempo di contabilizzazione upstream; mostrare esplicitamente la base temporale, refresh del costo non sposta una chiamata in un altro periodo. Retry reali generano record distinti, replays di scrittura aggiornano lo stesso record. Testare crash prima/dopo POST, concorrenza, recovery e invalidazione di pin. Nessuna garanzia exactly-once con un servizio esterno: rendere visibili i limiti.

### 4.4 Controllo spesa e ottimizzazione

- Limite USD configurabile direttamente su API key dedicata OpenRouter (consigliato; non serve management key in bBasket). Impostare un tetto iniziale basso durante smoke e una soglia di spesa personale scelta dall'utente prima di prove pagate. Non modificare la chiave OpenRouter da bBasket.
- Budget monetario locale mensile opzionale con avviso (default 80%, configurabile), blocco **nuove chiamate** cloud quando consuntivo+prenotazioni raggiungono il limite. Importo e reset espliciti, default budget disabilitato finché non scelto dall'admin; periodo calendario definito in UTC o timezone installazione (proposta Europe/Rome per UI, UTC per storage). Separare limite locale e limite upstream, che possono avere reset diversi. Includere pending e stima conservativa prima del POST, soprattutto se concorrenza futura >1; lock/transazione. Se prezzo sconosciuto o stima non attendibile e budget hard locale attivo, fail closed. Non chiamarlo tetto garantito: stima, richieste in volo e prezzi upstream possono divergere; tetto upstream resta protezione esterna. Non bloccare Sparky per budget cloud.
- `provider.sort: "price"` e `require_parameters: true` ove supportati, politica privacy sotto. Nessun fallback a un modello più caro, incluso free→paid. Preferire reasoning disattivato o low quando supportato e validato per quel modello/contratto; altrimenti non inviare parametro. Lasciare `maxOutputTokens` attuali (4096, nutrizione 8192) fino a misure di regressione; niente tagli indiscriminati. Salvare pricing snapshot indicativo per stima, non per consuntivo. Evitare probe periodici a pagamento, ricerca catalogo non inferenziale e riuso alias come oggi.

## 5. Dashboard e API reporting

Nuova sezione nel pannello amministrativo AI: schede «Configurazione» e «Consumi AI» (oppure route sorelle nello stesso gruppo). Angular standalone/Signals, riuso `ReceiptClient`, componenti condivisi, design system arancione chiaro/scuro, mobile-first. Non inviare raw dati o credenziali al browser. Nessun SDK OpenRouter nel frontend.

**Filtri:** oggi, ultimi 7/30 giorni, mese corrente, intervallo libero con data inizio/fine, provider (tutti/Sparky/OpenRouter), modello (anche storico non più nel catalogo), specialista, esito e stato costo. Timezone esplicita e conversione server-side a `[fromUtc,toUtc)`; limite intervalli/paginazione con default ragionevole (proposta 366 giorni max per query interattiva). Modelli distinti per provider+ID effettivo, con richiesto a fianco; se effettivo sconosciuto, bucket esplicito. Non filtrare via catalogo corrente.

**KPI:** totale USD noto del periodo; chiamate totali/successo/failure; token input/output, cache/reasoning se presenti; costo medio per job scontrino e per acquisizione nutrizione (denominatore = operazioni distinte con chiamate registrate nel periodo, con nota per job a cavallo dei periodi); costo sconosciuto/pending e chiamate senza token; latenza media/P50/P95 se calcolate; stato budget locale; limite e consumo chiave OpenRouter separati, ultimo aggiornamento.

**Visualizzazioni:** serie giornaliera di costo/token/call count; tabella costi per modello nel periodo (model, provider, specialista opzionale, chiamate, input/output token, costo totale, costo medio, errori, unknown); distribuzione costi per fase; dettaglio invocazioni paginato con data, provider/model, generation ID, esito, token, costo e latenza. Drill-down per operazione e CSV delle sole metriche, opzionale dopo MVP. Nessuna foto, testo stampato o link a ricevute di altri workspace. Mostrare almeno 6 decimali per microcosti oppure valuta adattiva, niente arrotondamento per singola riga prima di sommare. Costo zero gratuito distinto da «N/D» locale/unknown. Se dati incompleti, KPI indicato come «totale noto», non totale fatturato certo.

API proposte sotto `/api/v1/admin/ai/usage`:

| Metodo | Endpoint | Contenuto |
|---|---|---|
| GET | `/summary?from=...&to=...&provider=...&model=...&specialist=...` | KPI e copertura costi |
| GET | `/by-model?...` | breakdown per provider+modello effettivo, richiesto e altri indicatori |
| GET | `/by-specialist?...` | breakdown fase |
| GET | `/timeseries?...&granularity=day` | aggregazioni ordinate per periodo |
| GET | `/calls?...&cursor=...&limit=...` | dettaglio paginato sanitizzato |
| GET | `/key-status` | snapshot consumo/limite chiave, cache breve, errore indipendente |
| GET | `/budget` | stato budget locale |
| PUT | `/budget` | opzionale: aggiornamento limite con controllo concorrenza/audit |

Le route sono proposte, possono essere consolidate (es. un endpoint reporting con summary+breakdown) per minimizzare codice e round trip. Tutte autorizzate con `AiConfigurationAdmin`, antiforgery per mutazioni, input bounded; query SQL/EF aggregate server-side, niente download integrale del ledger in Angular. `Cache-Control: no-store` e verifica esclusione service worker dei dati admin. Aggiornamento al caricamento, cambio filtri e manual refresh; opzionale polling locale 15–30 s solo dashboard aperta (non chiamare OpenRouter a ogni poll). I costi diventano visibili appena scritti dopo la risposta, non token-by-token. Rigenerare OpenAPI e client TypeScript, non modificare a mano `types.gen.ts`.

## 6. Sicurezza e privacy: decisione architetturale obbligatoria

La baseline attuale esclude il cloud automatico. L'implementazione richiesta autorizza l'aggiunta del provider, non l'invio indiscriminato di documenti privati di utenti diversi. Aggiornare ADR/spec/AGENTS con ambito circoscritto: cloud solo se abilitato in deploy, chiave configurata, specialista esplicitamente assegnato a OpenRouter, autorizzazione applicabile al workspace/utente. Per installazioni multiutente proporre opt-in cloud per workspace distinto dall'opt-in mercato/catalogo, default off; verificarlo all'accodamento e prima di ciascuna chiamata (revoca blocca ulteriori invii). Per installazione personale, un amministratore-proprietario può abilitarlo esplicitamente per il proprio workspace. Non usare fallback verso cloud per errori locali. Non riutilizzare grant pubblicazione prezzi come consenso inferenza. Probe sintetico admin non deve contenere documenti personali.

(Aggiornamento ADR-35, OR11: `data_collection`/`zdr` sono il default protetto, rilassabili solo dall'amministratore AI dal pannello; `allow_fallbacks=false` e `require_parameters=true` restano fissi.) Policy OpenRouter default proposta: `data_collection: "deny"`, `zdr: true`, `require_parameters: true`, routing per prezzo tra endpoint conformi dello stesso modello; nessun rilassamento automatico quando il modello non è disponibile. ZDR non garantisce da solo residenza UE; non promettere conformità legale automatica. Mostrare all'utente che fotografie/testo/candidati delle fasi selezionate lasciano il server, e le policy possono rendere indisponibili alcuni modelli gratuiti. Nessun URL privato inviato, nessun dato di altri workspace, metadati delle foto rimossi dove previsto, payload bounded. Non inviare email, user ID, workspace ID o altri identificatori come campi opzionali del provider; niente raw input/output o request body nei log. Conservare la normale key in secret file separato, accessibile solo backend, nessuna eco in UI, log, process args, fixture, repo o immagini Docker. In release/local compose montaggio opzionale: non rendere il nuovo secret obbligatorio per chi non usa OpenRouter. Backup/restore e update/rollback devono preservare configurazioni locali e segreti separati; testare installazione su stack isolato e upgrade DB esistente, non reinstallazione distruttiva.

## 7. Task operativi per Codex

Proposta epic `OR` separata da T01–T36 (non rinumerare i task o modificare esiti G0–G5). Coordinatore aggiorna board/LATEST e registra nuovo gate OR; G6 Android fisico resta indipendente. Branch feature da dev, massimo 3 worker, review mirata. Identificatori proposti.

| Task | Attività / ownership | Dipendenze | Effort indicativo |
|---|---|---|---:|
| OR01 | ADR, conferma scope/privacy, spike SDK+usage, verifica mapping OpenRouter e protocollo layout con fixture sintetiche; contratti DTO congelati | — | 2–4 h |
| OR02 | Deployment multiprovider, router, provider HTTP/SDK, discovery cache/capability, errori e pin backward compatible | OR01 | 4–7 h |
| OR03 | Migration e ledger consumi; metering harness receipt/nutrition/probe, idempotenza/crash, riconciliazione, budget opzionale | OR01, integrazione OR02 | 5–9 h |
| OR04 | Store selezioni e API admin, configurazione cloud/consenso, probe, sicurezza; update script Compose/release | OR02, OR03 | 4–7 h |
| OR05 | Pannello Angular: provider/modello, filtri ricerca/prezzi, stato compatibilità, gestione errori, OpenAPI generato | OR04 | 3–5 h |
| OR06 | API aggregate + dashboard periodo/modello/fase, dettaglio, budget e stato key | OR03, OR04 | 4–7 h |
| OR07 | Trascrizione generalista se necessaria (adapter versionato, test geometry/layout) | OR01, OR02 | 3–7 h |
| OR08 | Smoke regressione Sparky + OpenRouter sintetico/live autorizzato; migrazione/rollback, review sicurezza, documentazione e gate | OR02–OR07 | 3–6 h |

**Totale indicativo:** 28–52 ore uomo-equivalenti AI-assisted/review, non durata garantita del coding agent. Se il layout nativo passa, OR07 si riduce alla validazione. CSV, alert esterni, gestione via UI delle chiavi e analytics provider-wide avanzate non sono nel percorso critico. Non introdurre benchmark massivi o nuovi framework. Se serve ridurre scope, prima consegnare discovery+scelta+metering end-to-end con Sparky transcriber, poi dashboard completa e compatibilità cloud transcriber; marcare la consegna parziale come tale.

### 7.1 Test essenziali (risk-based)

- **Regressione locale:** vecchi secret/env e revisioni JSON, Fake, Sparky-only, identico payload/schema/layout e no rete pubblica; test esistenti `AiHarnessTests`, `ReceiptExtractionBudgetTests`, `ReceiptExtractionTests`, suite DB/CI. Nuovo provider disabilitato non altera startup né deployment.
- **Discovery:** fixture catalogo con input/output modalities, prezzi stringa/nullable, model ID con slash e `:free`, modello testuale e multimodale, output-only non valido, schema/JSON/plain text, modello rimosso, cache stale, 401/429/5xx. Modelli di uguale alias su provider differenti, prezzi non numerici e zero espliciti.
- **Config/routing:** grant assente 403, ETag stale 412, provider diverso nello stesso snapshot, modifica una sola fase preserva le altre, pin già in coda invariato, secret mancante, revoca cloud, provider indisponibile senza fallback; mismatch modello restituito non accetta output.
- **Provider:** fixture HTTP non streaming con usage/cost/ID su successo, troncatura, schema invalido, risposta error senza usage, 402/429/5xx, cancel/timeout; nessun retry nascosto; bound response, TLS, no leak key, modello compatibile con payload. 402/chiave non autorizzata non ritentare automaticamente come errore transitorio. Policy `zdr` e `data_collection` effettive; mai allegare foto quando fase testo.
- **Contabilità:** pending prima del POST, duplicate generation idempotente, retry due righe, cancel pre/post, errore DB pre/post, recovery con ID, unknown senza ID, free 0 vs unknown null, Sparky N/A, nutrition/probe, token dettagli non duplicati, aggregazione precisa `decimal`, budget attivo, concurrency safe, periodi a cavallo di mezzanotte/DST, filtri per modello storico e richiesto/effettivo.
- **UI:** provider offline non blocca altro provider, selezione filtrata per fase, salvataggio/ETag, errori chiari, nessun secret in client, dashboard intervallo libero e breakdown per modello con dati sintetici verificabili, mobile/desktop chiaro/scuro. OpenAPI check, lint/typecheck/build, test regressione essenziali.
- **Live:** prima Sparky smoke su profilo privato già autorizzato, senza modifica servizio globale; poi OpenRouter con chiave dedicata e tetto esplicito su testo sintetico e immagine sintetica, cinque specialisti, pipeline tutta cloud e pipeline mista. Solo dopo consenso specifico, piccolo campione X2/G5 reale (scontrino breve, lungo, pagamenti multipli e 1 etichetta multi-foto) con costo/qualità misurati. Confrontare somma per generation ID con OpenRouter Activity/GET generation e differenza aggregata GET key; isolare la chiave bBasket per evitare costi di altre app. Nessun PASS live senza esecuzione documentata. CI sempre fake/replay, no key esterna.

### 7.2 Gate di accettazione OR

- OR-G1: configurazione multiprovider e upgrade esistente senza perdita selezioni; Sparky-only invariato; fake invariato.
- OR-G2: selezione modello per tutte le cinque fasi, catalogo dinamico, filtro modality e probe; layout cloud compatibile dimostrato oppure gate incompleto esplicito.
- OR-G3: costi per chiamata reali o unknown, anche failure/retry e nutrizione, dashboard filtro periodo+modello con somme verificabili; confronto con costo upstream su campione isolato.
- OR-G4: policy cloud/consenso, secret isolation, nessun fallback automatico, deployment/upgrade e smoke reali autorizzati; CI verde, handoff e rollback documentati. Se manca API key o autorizzazione economica/dati, completare fake/replay e fermare solo il live: gate BLOCKED, non PASS.

## 8. File di riferimento e impatto previsto

Link fissati allo SHA verificato, non a una versione mutabile del branch. I nomi delle nuove classi/API/tabella sono proposte; Codex può adattarli alle convenzioni effettive senza cambiare invarianti.

- [AiTypes.cs](https://github.com/babbubba/bBasket/blob/62b97ba54097a55141367e89eeccc99fae12654c/src/backend/bBasket.Infrastructure/Ai/AiTypes.cs), [AiDeployment.cs](https://github.com/babbubba/bBasket/blob/62b97ba54097a55141367e89eeccc99fae12654c/src/backend/bBasket.Infrastructure/Ai/AiDeployment.cs), [AiRegistration.cs](https://github.com/babbubba/bBasket/blob/62b97ba54097a55141367e89eeccc99fae12654c/src/backend/bBasket.Infrastructure/Ai/AiRegistration.cs), [AiProviders.cs](https://github.com/babbubba/bBasket/blob/62b97ba54097a55141367e89eeccc99fae12654c/src/backend/bBasket.Infrastructure/Ai/AiProviders.cs).
- [AiConfigurationStore.cs](https://github.com/babbubba/bBasket/blob/62b97ba54097a55141367e89eeccc99fae12654c/src/backend/bBasket.Infrastructure/Ai/AiConfigurationStore.cs), [AiHarness.cs](https://github.com/babbubba/bBasket/blob/62b97ba54097a55141367e89eeccc99fae12654c/src/backend/bBasket.Infrastructure/Ai/AiHarness.cs), [AiContracts.cs](https://github.com/babbubba/bBasket/blob/62b97ba54097a55141367e89eeccc99fae12654c/src/backend/bBasket.Infrastructure/Ai/AiContracts.cs).
- [AiConfigurationEndpoints.cs](https://github.com/babbubba/bBasket/blob/62b97ba54097a55141367e89eeccc99fae12654c/src/backend/bBasket.Api/Ai/AiConfigurationEndpoints.cs), [Program.cs](https://github.com/babbubba/bBasket/blob/62b97ba54097a55141367e89eeccc99fae12654c/src/backend/bBasket.Api/Program.cs).
- [ProcessingJobStore.cs](https://github.com/babbubba/bBasket/blob/62b97ba54097a55141367e89eeccc99fae12654c/src/backend/bBasket.Infrastructure/Processing/ProcessingJobStore.cs), [ReceiptExtractionBudget.cs](https://github.com/babbubba/bBasket/blob/62b97ba54097a55141367e89eeccc99fae12654c/src/backend/bBasket.Infrastructure/Extraction/ReceiptExtractionBudget.cs), [ReceiptExtractorStage.cs](https://github.com/babbubba/bBasket/blob/62b97ba54097a55141367e89eeccc99fae12654c/src/backend/bBasket.Infrastructure/Extraction/ReceiptExtractorStage.cs), [NutritionPhotos.cs](https://github.com/babbubba/bBasket/blob/62b97ba54097a55141367e89eeccc99fae12654c/src/backend/bBasket.Api/Catalog/NutritionPhotos.cs).
- [ai-admin.ts](https://github.com/babbubba/bBasket/blob/62b97ba54097a55141367e89eeccc99fae12654c/src/frontend/src/app/admin/ai-admin.ts), [ai-admin.html](https://github.com/babbubba/bBasket/blob/62b97ba54097a55141367e89eeccc99fae12654c/src/frontend/src/app/admin/ai-admin.html), `src/frontend/openapi/api-v1.json`, client generato e nuovi componenti usage.
- [compose.yaml](https://github.com/babbubba/bBasket/blob/62b97ba54097a55141367e89eeccc99fae12654c/compose.yaml), [deploy/release/compose.yaml](https://github.com/babbubba/bBasket/blob/62b97ba54097a55141367e89eeccc99fae12654c/deploy/release/compose.yaml), [release README](https://github.com/babbubba/bBasket/blob/62b97ba54097a55141367e89eeccc99fae12654c/deploy/release/README.md), script install/update/backup/restore da adeguare e verificare.
- [AiHarnessTests.cs](https://github.com/babbubba/bBasket/blob/62b97ba54097a55141367e89eeccc99fae12654c/tests/bBasket.Api.Tests/AiHarnessTests.cs), migration EF, test integration DB/API e frontend.
- [AGENTS.md](https://github.com/babbubba/bBasket/blob/62b97ba54097a55141367e89eeccc99fae12654c/AGENTS.md), [Spec 05](https://github.com/babbubba/bBasket/blob/62b97ba54097a55141367e89eeccc99fae12654c/docs/spec/05-ai-harness.md), [Evidenza X2](https://github.com/babbubba/bBasket/blob/62b97ba54097a55141367e89eeccc99fae12654c/docs/evidence/20261201-X2-integration-live.md), [LATEST](https://github.com/babbubba/bBasket/blob/dev/docs/handoffs/LATEST.md).

## 9. Documentazione OpenRouter verificata

- [List models](https://openrouter.ai/docs/api/api-reference/models/get-models) — catalogo e filtri.
- [List endpoints](https://openrouter.ai/docs/api/api-reference/endpoints/list-endpoints) — provider/endpoint del modello.
- [Chat completions](https://openrouter.ai/docs/api/api-reference/chat/send-chat-completion-request) e [response example](https://learn.openrouter.ai/courses/first-request/read-the-response) — envelope, `usage.cost`, ID, modello, finish reason.
- [Get generation](https://openrouter.ai/docs/api/api-reference/generations/get-generation) — dettaglio e usage per ID.
- [Get current key](https://openrouter.ai/docs/api/api-reference/api-keys/get-current-key) — consumi e limiti chiave.
- [Provider selection](https://openrouter.ai/docs/guides/routing/provider-selection) e [routing controls](https://learn.openrouter.ai/courses/control-routing/provider-selection) — filtri provider, parametri e ZDR.
- [Structured outputs](https://openrouter.ai/blog/tutorials/structured-output-llm/) — schema e `require_parameters`, limiti di compatibilità.
- [AI data residency](https://openrouter.ai/docs/guides/get-started/sovereign-ai) — data collection e ZDR, distinzione residenza.
- [Vision / image input](https://openrouter.ai/collections/vision-models) — contenuto multimodale, base64.
- [Spend controls](https://openrouter.ai/blog/tutorials/team-spend-controls-setup/) e [Activity](https://openrouter.ai/activity) — tetti e confronto addebiti.

## 10. Limiti della revisione e mandato operativo

Revisione statica mirata dei file reali elencati, non audit completo del repository; non ho eseguito build, test, inferenze o verificato istanza personale, chiave, SDK a runtime, schema dei nuovi endpoint o modelli disponibili al momento di una chiamata autenticata. I punti da risolvere in OR01 sono: esposizione esatta di `usage.cost` nel bridge attuale, compatibilità reale del transcriber cloud, versione/protocollo pin, policy cloud e requisiti di consenso. Il catalogo è dinamico e nessun modello specifico è promesso come compatibile o a prezzo fisso. Non ripetere progettazione generale né riaprire milestone approvate.

**Prompt operativo suggerito per Codex (dopo approvazione del piano):**

> Implementa l'epic OR del piano bBasket OpenRouter v1.1 sul branch dev, seguendo AGENTS.md e lo stato Git attuale. Conserva Sparky/Fake e i job/configurazioni esistenti. Delega task con ownership, rispetta i gate OR e mantieni test risk-based. Prima di scrivere codice verifica gli esatti punti di aggancio e aggiorna ADR/spec/board senza modificare gli esiti storici. Usa la pipeline e il budget di chiamate esistenti. Non introdurre fallback cloud automatici, non pubblicare segreti o foto, non eseguire chiamate pagate o inviare documenti reali senza autorizzazione e limite concordato. Integra incrementi verificati su dev solo nei limiti del mandato ricevuto. Se manca la chiave, prosegui con fixture/replay e segnala il gate live come BLOCKED; non dichiararlo PASS. Non modificare servizi globali di Sparky né reinstallare l'ambiente personale. Consegna evidenze, migrazione/rollback, file e handoff individuali e coordinatore.
