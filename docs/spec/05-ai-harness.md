# 05 — Harness AI specialistico

## Decisione
Un harness .NET comune; specialisti indipendenti con prompt/schema/validator/model/config/metriche propri; orchestratore deterministico, non multi-agent autonomo. Specialista runtime ≠ subagente Codex. MAF solo spike opzionale: adottare dentro adapter se benchmark e compatibilità giustificano; un unico sistema job/retry/stato. Nessun SQL/shell/filesystem/rete arbitraria, mutazioni globali o dati di altri tenant. Immagini e output non fidati: ignorare istruzioni stampate. Non considerare confidenza autodeclarata come prova.

## Interfacce logiche
IAiProvider.InvokeAsync(AiRequest, CancellationToken);
IReceiptExtractor.ExtractAsync(ReceiptInput, ct);
IProductResolver.ResolveAsync(UnresolvedBatch, ct);
IMerchandiseClassifier.ClassifyAsync(UnclassifiedBatch, ct);
INutritionExtractor.ExtractAsync(NutritionInput, ct);
IReceiptRepair.RepairAsync(RepairInput, ct) opzionale.
AiRequest: specialistId, correlationId, modelId, promptVersion, schemaVersion, bounded messages/images/candidates, output limits, timeout, allowedTools. AiResult<T>: parsed result oppure typed failure, provider/model, latency, request/response sizes, tokens if provided, warnings/tools, raw reference protetta. Errori: unavailable/timeout/cancelled/contextLimit/invalidSchema/malformedOutput/unsupportedCapability/rateLimited/budgetExceeded. No generic catch success. Prompt registry e schema versionati immutabili per run; JSON Schema file sotto feature, snapshot test. Adapter OpenAI-compatible HttpClient/SDK verificato, fake/replay in CI. Validazione server-side anche con structured outputs. Nessun fallback cloud automatico.

## Routing obbligatorio
receipt job → ReceiptExtractor vision → strict schema → reconcile deterministico → opzionale repair mirato e revalidate → resolve store → exact alias/code/GTIN lookup → ProductResolver solo batch righe irrisolte con bounded candidates → validate IDs → MerchandiseClassifier solo prodotti non classificati → draft review → human confirm/curator approve.
nutrition job → NutritionExtractor vision → validate → draft → review/approve.
Known verified alias salta resolver/classifier, non vision. Store/chain ignoti non auto-match. Dedup richieste candidate senza collassare righe; errori resolver/classifier lasciano unresolved e review. Failure vision → manuale. Repair non inventa prezzi per quadratura. Checkpoint stage legato a input version; edit invalida suggerimenti coinvolti. Context indipendenti per job/tenant, no memoria conversazionale globale. Inizialmente stesso Qwen possibile per tutti, modelli testuali piccoli in futuro. Concorrenza GPU 1 da misurare.

## Contratti v1
ReceiptExtraction:
    {
      "merchant":{"chainName":null,"legalName":null,"vatNumber":null,"storeAddress":null,"storeCode":null},
      "document":{"localDate":null,"localTime":null,"number":null,"currency":null,"total":null,"taxTotal":null},
      "lines":[{"sequence":1,"rawText":"...","kind":"Unknown","quantity":null,"saleUnit":null,
        "unitPrice":null,"lineAmount":null,"vatRate":null,"printedProductCode":null,"pageIndex":0,"evidence":[]}],
      "adjustments":[{"rawText":"...","lineSequence":null,"amount":null,"kind":"Unknown","alreadyIncluded":null}],
      "payments":[{"method":"Unknown","amount":null,"tendered":null,"change":null,"rawText":"..."}],
      "warnings":[]
    }
Esempio non golden. Required containers, nullable campi illeggibili, enum, additionalProperties:false ove possibile, decimal string invariant proposta, no ambiguità numerica, limiti stringhe/array, sequence unica, line refs valide, range/date/unit. Evidence fieldPath/pageIndex/printedText/optional normalized bbox/readStatus, non inventare bbox. No DB ID nell'estrazione; valuta solo evidenza o conferma.
ProductResolver: per backend lineId, decision Candidate/NewProposal/Ambiguous/Unknown, candidateProductId/formatId nullable in whitelist, proposedName/brand/format hints con evidenza, evidenceRefs, reason, uncertainty. No equivalenza SKU da somiglianza sola.
MerchandiseClassifier: correlationId prodotto/proposta, decision Existing/Propose/Ambiguous/Unknown, merchandiseProductId o proposedCanonicalName/categoryCandidateId, reason. No categorie create silenziosamente.
NutritionExtraction: baseQuantity, baseUnit, portionSize nullable, nutrients array {code,value,unit,qualifier,rawText,evidence}, warnings; solo valori etichetta.
ReceiptRepair: allowed fieldPath/new proposed value/evidence/reason, no patch arbitraria. Revalidate e review.
Ogni schema ha contract tests su JSON malformato, required/null/zero, limiti, ID inventati, input ostile. Conservare output raw solo con accesso/retention privati.

## Tool calling condizionale
B baseline preferisce retrieval .NET: exact lookup, pg_trgm, GTIN, filtri, top K (proposta 10/item, 20 item/batch). C solo se spike: SearchProducts, FindProductByGtin, SearchReceiptAliases, GetProductDetails, SearchMerchandiseProducts, GetMerchandiseCategories, GetRetailerProducts. DTO bounded, approved catalog e solo draft workspace corrente se necessario, typed allowlist, validazione argomenti e ID; read-only, max 3 tool call/batch proposti, no SQL/free query/recursion. Se provider non supporta tool calling nativo, B; no parsing pseudo-tool dal testo.

## Gate provider (M0)
URL OpenAI-compatible e key da secret config privata (mai in repo); consultare configurazioni precedenti solo se autorizzati. GET /v1/models, identificare modello vision effettivo (Qwen3.5 candidato, non garantito), POST /v1/chat/completions con immagine consentita, verify projector/capability, image_url syntax, JSON schema separato, tool calling separato. Registrare model/build/quantization/context/latency/status sanitizzati. Confermare licenza/uso hardware e canale privato TLS/VPN; non pubblicare endpoint; backend unico client. Indisponibile → fake/manuale, gate live bloccato. Proposta budget: primary vision 1 + repair max 1, resolver/classifier batch bounded, max 8 call totali/job (verificare scontrini lunghi), timeout/job deadline configurati dopo spike, retry transient e cancel. Esaurimento budget → bozza parziale con warning.

## Eval
A generalista + stesso validatore; B specialisti con lookup; C tool calling soltanto se utile/supportato. Stesso holdout congelato/catalog snapshot, modelli/prompt/settings annotati, cold/warm distinti, niente leakage fra train/holdout. Misurare precision/recall righe, exact field accuracy/importi, quadratura, false match, recall alias, correction time, latency/calls/token/memoria se disponibile, failure per stage. B baseline; repair/tool opzionali soltanto con miglioramento misurato e nessuna regressione sicurezza. Test prompt injection su testo/immagine, timeout/restart, long receipts, ID altrui, invalid output.
