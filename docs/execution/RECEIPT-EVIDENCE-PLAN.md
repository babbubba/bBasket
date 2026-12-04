# Epic EV — evidenza canonica e associazione spaziale degli importi dello scontrino

Piano di progetto e di esecuzione per [ADR-36](../adr/DECISIONS.md#adr-36). Stato: **proposta**, da approvare per le parti marcate «Decisione» in §13. Nessun codice di produzione scritto in questa fase. Branch di lavoro `fix/receipt-evidence-amounts` (worktree `bBasket-evidence`) da `dev` `ead6832`.

Fonti: [04-receipts](../spec/04-receipts.md) (estrazione, contabilità, validazione), [05-ai-harness](../spec/05-ai-harness.md) (contratti, raw output, riproducibilità), [02-architecture](../spec/02-architecture.md) (storage, raw TTL), [03-domain](../spec/03-domain.md) e [06-prices-nutrition](../spec/06-prices-nutrition.md) (mercato), ADR-08/09/12/20/21/26/30/31/33/34. Prove: diagnosi privata del 2026-12-03 (dati, layout, harness offline di 32 esecuzioni) conservata fuori dal repository; qui si riportano solo meccanismi e riferimenti al codice, mai contenuto di scontrini reali.

## 1. Difetti provati

| ID | Difetto | Dove (dev `ead6832`) | Effetto | Silenzioso |
|---|---|---|---|---|
| D1 | Il lettore `receipt-layout-json-v1` tiene `text` del modello quando differisce dalle celle unite: per le righe `TableRow` con `text` = sola descrizione, prezzo e IVA restano solo in `Cells` | `ReceiptLayoutJsonReader.ToLine` (59-81) | nessun token N per prezzo/IVA | no (UnreadAmount) |
| D2 | `Prepare` crea token solo da `line.Text`; `Prompt` mostra le celle unite da ` \| ` ma senza ID per il loro contenuto né coordinate; il checkpoint salva solo `Text` del frammento (Role/Cells persi) | `ReceiptReferenceAssembler.Prepare` (35-59), `Prompt` (66-70), `Assemble` (404-405), `AiReceiptFragment` | l'interprete può solo rispondere `amount: null` → `UnreadAmount/MissingToken` | no |
| D3 | `Widen` allarga solo di ±1 in ordine di stampa o per `SameVisualRow`, e solo per token nominati dalla risposta; con `amount: null` non recupera nulla. Il fatto `Total` non passa da `Widen` | `Widen` (462-475), fatti (91-113) | `MissingFact:Total` quando etichetta e importo sono box separati e il modello cita solo l'etichetta | no |
| D4 | `Resolve` verifica solo l'appartenenza del token ai frammenti citati, mai la coerenza spaziale dei frammenti citati esplicitamente | `Resolve` (501-515) | prezzi ruotati di una riga accettati, ledger `Reconciled`, 0 anomalie, 0 warning | **sì** |
| D5 | Una riga economica classificata `Note` è allegata come annotazione se il suo testo non contiene un token money (con D1 il token non esiste) | annotazioni (303-343) | sconto stampato perso | **sì** |
| D6 | Fusione tile: due letture discordanti della stessa riga nell'overlap sono «lasciate al taglio»; se i centri cadono dal lato sbagliato sono scartate entrambe (o tenute entrambe), senza marcare il layout incompleto | `ReceiptTranscription.Merge` (175-235) | riga persa (o duplicata) | **sì** |
| D7 | L'interprete non vede coordinate; `BoxQuality` (Detected/Estimated/Refined) esiste ma nessuna regola ne usa l'incertezza | `AiBoxQuality`, `ReceiptBoxRefiner` | associazioni solo per ordine/testo | — |
| D8 | Il mercato condiviso riceve prezzi di revisioni `Reconciled` senza alcun fatto sull'affidabilità dell'associazione importo↔riga | `PricePublicationPolicy.Decide`, `PriceProjection.ReevaluateAsync` | un'associazione errata confermata con un click può diventare osservazione globale | **sì** (conseguenza di D4) |

Percorso nativo `receipt-layout-v1` (LFM): `Text` = celle unite (`ReceiptLayoutReader` 37/74), nessuna perdita (scenari NAT). Va preservato (§10).

## 2. Principi vincolanti

1. Testo stampato intatto; i valori si leggono sempre da token stampati, mai dal modello (invariato).
2. Ipotesi AI separate dai fatti: l'associazione importo↔riga proposta dal modello è un'ipotesi che il backend **verifica** con la geometria; un esito non verificabile resta dichiarato tale.
3. Nessuna perdita o conflitto silenzioso: ogni importo stampato finisce in un evento accettato, in un'anomalia o in un'incompletezza esplicita.
4. Nessuna euristica per insegna o formato: solo regole su ruoli, celle, ordine di stampa e geometria normalizzata.
5. In dubbio non si associa e non si pubblica: mai forzare un legame per far quadrare; quadratura ≠ correttezza.
6. Riuso: System.Text.Json, JsonSchema.Net, SkiaSharp, Quartz, `IObjectStorage`, Data Protection; nessuna nuova dipendenza.

## 3. Rappresentazione canonica dell'evidenza (requisito 1)

Una sola rappresentazione per segmento, costruita deterministicamente dal layout (nativo o JSON) e usata da prompt, assembler, checkpoint e diagnostica.

`ReceiptEvidence` (nuovo `Extraction/ReceiptEvidence.cs`, sostituisce i record annidati `ReceiptReferenceAssembler.Fragment/Token/Evidence`):

| Elemento | Campi | Regola |
|---|---|---|
| `EvidenceLine` (ID `L{n}`) | `Order`, `Text` (canonico), `Role`, `Cells[]?`, `TranscriberText?`, `Box?`, `RawBox?`, `BoxQuality`, `Provenance`, `Conflicts[]` | vedi sotto |
| `Cells[i]` | testo cella normalizzato, `Span` (offset in `Text`) | `""` conservata |
| `EvidenceToken` (ID `N{n}`) | `LineId`, `CellIndex?`, `Span`, `Printed`, `Form`, `Value` | derivati da `Text` canonico, mai persistiti (ricalcolabili) |
| `Provenance` | `TranscriberContract` (`receipt-layout-v1` \| `receipt-layout-json-v1`), `ProviderKind`, `TileIndex`, `TileCount`, `MergeOutcome` (`Single\|CutKept\|FusedFuller\|ConflictKept`) | dal pin e dalla fusione; nessun model ID libero oltre al pin già registrato |
| `Conflicts[]` | codici: `TextCellsDisagree`, `AmountOnlyInText`, `TileReadDisagreement`, `TileEconomicDisagreement`, `TileRowDuplicated` + testo alternativo privato | mai scartati in silenzio |
| `Geometry` | `Box` normalizzato al segmento, `RawBox` (prima del raffinamento), `BoxQuality`, tolleranza verticale derivata (§4) | `Box` null = posizione ignota |

**Testo canonico.** Se la riga ha celle non vuote, `Text` = celle non vuote unite da uno spazio (identico al lettore nativo). Il `text` del modello JSON, se diverso, è conservato come `TranscriberText`:
- se le sue parole sono una sottosequenza ordinata delle parole delle celle → nessun conflitto (caso D1: descrizione sola);
- altrimenti conflitto `TextCellsDisagree` (riga marcata, layout incompleto se il testo contiene un importo non presente nelle celle: `AmountOnlyInText`).
Righe senza celle: invariato (`Text` = testo stampato).

**Token.** Si tokenizza `Text` canonico esattamente come oggi (stessa regex, stesso ordine, stessi ID); `CellIndex` è attribuito per offset. Così, per ogni riga in cui `Text` era già uguale alle celle unite (sempre nel nativo), ID e prompt v5 restano identici byte per byte.

**Persistenza.** `AiReceiptFragment` (checkpoint `processing.receipt_extraction_segments.parsed_json`, jsonb) e `AiReceiptWireFragment` ricevono campi additivi opzionali `Role`, `Cells`, `TranscriberText`, `RawBbox`, `Provenance`, `Conflicts`. Nessuna migrazione SQL: i checkpoint esistenti si leggono con valori null. `RawPrintedFragment.RawText` riceve il testo canonico (come già per il nativo).

## 4. Geometria e incertezza (requisiti 2-3)

Regola versionata `spatial-v1` (costanti in `ReceiptSpatialRules`, testate; scelte tecniche reversibili).

- Intervallo verticale di una riga: `[y − δ, y + h + δ]` in coordinate del segmento, con `δ` per qualità: `Refined` 0,10·h; `Detected` 0,25·h; `Estimated` 0,50·h (la quota di regione può cadere sulla riga vicina, vedi `AiBoxQuality`); box null → posizione ignota.
- `VisualRow`: raggruppamento deterministico per sovrapposizione nominale (≥ ½ altezza minore, regola attuale `SameVisualRow`) in ordine di centro; ogni riga sa se il suo intervallo di incertezza tocca la riga visiva adiacente (`Ambiguous`).
- Valutazione robusta: un esito è `Verified` solo se vale per ogni posizione entro tolleranza; `Conflict` solo se vale per ogni posizione entro tolleranza; altrimenti `Unverified`. Senza box: `Unverified`. Così le coordinate `Estimated` non producono né falsi verificati né falsi conflitti.

## 5. Validazione delle associazioni economiche (requisiti 2-3-6)

Per ogni evento accettato con importo (Item/Service/Deposit/Return/Discount/Rounding/AppliedPayment/Tendered/Change) e per i campi opzionali (Quantity, UnitPrice, VatRate) e per il fatto `Total`, l'assembler calcola l'esito tra la riga descrittiva/etichetta e la riga del token:

| Esito | Condizione | Effetto |
|---|---|---|
| `SameRow` → **Verified** | token nella stessa riga canonica (cella) o nella stessa `VisualRow` | accettato |
| `Stacked` → **Verified/Unverified** | token sotto la propria descrizione, prima (verticalmente) della prima riga dell'evento successivo e non su una riga che ospita la descrizione di un altro evento accettato (righe «6 X 0,59» + importo) | accettato |
| `Foreign` → **Conflict** | la riga del token contiene la descrizione di un **altro** evento accettato e non la propria | importo scartato, riga conservata con importo null, anomalia `AmountAssociationConflict`, layout incompleto |
| `Crossed` → **Conflict** | ordine verticale degli importi non monotono rispetto all'ordine delle descrizioni oltre tolleranza | come sopra, per entrambi gli eventi |
| ignoto | box mancanti o ambigui | accettato, `Unverified`, warning `AmountAssociationUnverified` |

Il controllo vale anche per riferimenti citati esplicitamente (chiude D4: il caso «prezzi ruotati di una riga» diventa `Foreign` per ogni riga). Per i campi opzionali un `Conflict` scarta solo il campo (`DroppedField`, motivo `SpatialConflict`).

**Recupero deterministico** (estende `CitedAmount`, mai inventa):
- evento d'acquisto con `amount: null` (o token rifiutato) la cui riga visiva `Verified` contiene esattamente un token money non usato, in un frammento non citato da altri → importo recuperato, warning `AmountFromVisualRow`;
- fatto `Total` che cita solo l'etichetta: stesso recupero sulla riga visiva `Verified`; senza box, solo se il frammento adiacente in ordine di stampa contiene un solo token money e nient'altro che valuta → warning `TotalFromAdjacentRow`. Altrimenti `MissingFact:Total` + anomalia `DroppedField` come oggi (requisito 6, verificato separatamente da test dedicati H4/H4C/H4CN).

**Stato per riga.** L'assembler emette per ogni linea `AmountAssociation` ∈ {`Verified`, `Unverified`, `Conflict`} (campo additivo su `AiReceiptWireLine`/`AiReceiptLine`), base del gating di mercato (§8).

## 6. Righe economiche interpretate come Note (requisito 4)

Una riga citata come `Note` non è allegabile se: contiene un token money non zero (ora anche dalle celle, grazie a §3), **oppure** la sua riga visiva contiene un token money non citato da nessun evento, **oppure** è una `TableRow` con cifre in una cella successiva alla prima. In tutti i casi: anomalia `UncoveredAmount` con motivo `AmountOnAnnotationRow` (esistente) o `EconomicRowAsNote` (nuovo, per l'importo sulla stessa riga visiva), layout incompleto. Mai riclassificazione automatica a sconto.

## 7. Fusione delle tile (requisito 5)

In `ReceiptTranscription.Merge`, per ogni coppia della stessa posizione nell'overlap (centri entro ½ altezza minima; il ruolo **non** è più condizione di accoppiamento ma è confrontato):
- testi uguali o lettura strettamente più completa: invariato (`MergeOutcome` `CutKept`/`FusedFuller`);
- letture discordanti, una sola tenuta dal taglio: tenuta, conflitto `TileReadDisagreement` con testo alternativo; se i token money differiscono → `TileEconomicDisagreement` e layout incompleto;
- discordanti e **entrambe scartate**: si tiene la lettura il cui centro è più interno alla propria tile (superiore a parità), conflitto + layout incompleto (chiude D6);
- discordanti e **entrambe tenute**: si tiene una sola lettura con la stessa regola, conflitto `TileRowDuplicated` + layout incompleto (evita doppio conteggio).
I conflitti viaggiano sulle righe (`AiLayoutLine.Conflicts`, poi `EvidenceLine.Conflicts`) e `Incomplete` resta il flag del layout; l'assembler (WP-B) converte ogni conflitto economico o di riga in anomalia `TileMergeConflict` (codice nuovo, `Open`, blocca la conferma ordinaria come ogni anomalia) con il testo alternativo, e `TextCellsDisagree`/`AmountOnlyInText` (§3) in `UncoveredAmount` con motivo omonimo.

## 8. Gating dei prezzi condivisi (requisito 8)

Verificato: le osservazioni globali nascono solo da `PriceProjection.RevisionPublishedAsync`/`ReevaluateAsync` su revisioni pubblicate da conferma umana; `PricePublicationPolicy.Decide` richiede ricevuta attiva, revisione corrente, `Reconciled`, riga Product, identità verificate, quantità/unità/valuta, attribuzione sconti, autorizzazione Price. Le anomalie aperte rendono la copertura incompleta e bloccano la conferma ordinaria (`ReceiptLedger` `IncompleteCoverage`), ma un'eccezione autorizzata o un'associazione errata non segnalata (D4) arrivano comunque a `Reconciled`.

Proposta:
- nuova colonna `personal.receipt_line_versions.amount_association` (`NotAssessed | Verified | Unverified | Conflict | Manual`, default `NotAssessed`, vincolo check); il mapper la valorizza dall'estrazione, ogni modifica manuale dell'importo la porta a `Manual`, la pubblicazione la copia nella revisione;
- `PriceSourceFacts.AmountAssociation`; `Decide`: `Conflict` o `Unverified` → `PendingReview` motivo `AmountAssociationUnverified`; `Verified`, `Manual`, `NotAssessed` (storico) → regole attuali. Policy `eligibility-v2`;
- azione esplicita del proprietario per attestare una riga `Unverified` (equivale a `Manual` senza cambiare l'importo), audit nella revisione successiva; senza attestazione il prezzo resta privato.
Vedi Decisione D4 (§13) per gli effetti su storico e regola di versione.

## 9. Modalità diagnostica strutturata (requisito 10)

Coerente con 02 («raw payload disabilitato di default o TTL breve configurabile e accesso ristretto») e 05 («conservare output raw solo con accesso/retention privati»).

- **Attivazione:** solo configurazione di deploy `Diagnostics:ReceiptExtraction:Enabled=false` (default), `RetentionHours` (default 72, massimo 336), `MaxBytesPerJob` (default 4 MiB). Non modificabile da UI. Disattivata = nessuna cattura, nessun overhead oltre a un controllo booleano.
- **Artefatti per job/segmento/tile (JSON, schema `extraction-diagnostics-v1`):** SHA-256 e dimensioni dell'immagine della tile (mai i byte: l'originale è già conservato), contratto/versione/provider/modello del pin, prompt dell'interprete, risposta grezza del trascrittore e dell'interprete (testo restituito dal provider, senza header né chiavi), layout letto, raffinato, fuso, evidenza canonica, esiti spaziali, estrazione assemblata, ledger/validazione e anomalie.
- **Storage:** `IObjectStorage` del workspace (chiavi opache `diagnostics/{jobId}/…`), indice `processing.receipt_extraction_diagnostics` (workspace_id, receipt_id, job_id, page, segment, tile, stage, object_key, sha256, bytes, created_at, expires_at). Cifratura a riposo con Data Protection: Decisione D6.
- **Accesso:** endpoint `GET /api/v1/receipts/{receiptId}/jobs/{jobId}/diagnostics` (elenco) e `…/diagnostics/{artifactId}` (contenuto), solo principal con capability `AiConfigurationAdmin` **e** membro del workspace proprietario (nessun accesso cross-workspace, coerente con ADR-21); 404 se scaduto o disattivato; ogni lettura auditata (utente, job, artefatto; mai contenuto). Decisione D5.
- **Retention:** job Quartz ricorrente (stesso scheduler) che elimina oggetti e righe scaduti; controllo di scadenza anche in lettura. Non tocca originali, revisioni né checkpoint.
- **Log:** mai contenuto; solo conteggi e byte (come oggi `AiHarness`).
- Sostituisce la cattura live dell'harness diagnostico (non portata nel repo).

## 10. Preservazione del percorso nativo (requisito 9)

Prima di ogni modifica (fase 0) si congela un golden: per tutte le fixture native esistenti (`ReceiptLayoutReaderTests`, `ReceiptReferenceAssemblerTests`, scenario NAT sintetico) si serializzano `Prepare` (ID, testo, token), `Prompt` v5 e `Assemble` (righe, importi, anomalie, warning). Dopo le modifiche: identità byte per byte di evidenza e prompt v5; identità dell'esito di `Assemble`, con sola eccezione ammessa di nuovi esiti spaziali (`AmountAssociation`, warning `AmountAssociationUnverified`) elencati esplicitamente nel diff del golden e approvati in review. Prompt v6 (se adottato) cambia il prompt anche per il nativo: confronto separato, nessun cambiamento di token/ID.

## 11. Prompt dell'interprete e versione di contratto (requisito 2)

Valutazione: le bbox complete nel prompt costano ~20 byte per frammento (fino a ~8 KB a 400 righe, limite input harness 32 KB), sono `Estimated` per il trascrittore cloud e indurrebbero il modello a fare geometria. Alternativa equivalente e compatta: per ogni frammento `row` (ID della `VisualRow`, `null` se ignota o ambigua) e, per i token, `cell` (indice di cella). Il modello cita allora descrizione e importo della stessa riga; la **sicurezza resta nel controllo deterministico §5**, che non dipende dal prompt.

- Nuovo contratto `receipt-interpret-v6` = v5 + campi `row`/`cell` nel prompt + una frase («an amount belongs to the article printed on the same row; cite fragments of one row»). Lo schema di risposta resta quello di v5 (nessun campo nuovo in output): file `Ai/Schemas/receipt-interpret-v6.json` copia di v5, v5 resta nell'assembly come contratto superato (convenzione esistente), commento con la motivazione, test snapshot del prompt e di `AiHarnessTests`.
- `AiContracts.Receipt` passa a v6 solo dopo replay/live smoke autorizzato (Decisione D3); fino ad allora il codice v6 esiste ma non è il default. Misurare dimensione input su 400 righe sintetiche (< 32 KB) e fallire con `ContextLimit` esplicito oltre il limite.

## 12. Work package, ownership e sequenza

Fase 0 (seriale, breve): congelamento dei contratti condivisi. Fase 1 (parallela): WP-A…WP-F con file disgiunti. Fase 2: integrazione su `dev` in ordine A → C → B → D → E → G → F (matrice finale). Migrazioni EF serializzate: **D prima di E** (entrambe toccano `BasketDbContextModelSnapshot.cs`), rigenerate dopo rebase; coordinarsi con X4 (altra sessione) se aggiunge migrazioni. OpenAPI (`src/frontend/openapi/api-v1.json`) e client rigenerati solo da D poi da E/G dopo rebase.

### Fase 0 — EV00 contratti (owner WP-A, Sol high)
File: `Ai/AiTypes.cs`, `Ai/AiReceiptWireTypes.cs`, nuovo `Extraction/ReceiptEvidence.cs` (spostamento dei record `Fragment/Token/Evidence` dall'assembler, campi nuovi con default), `ReceiptReferenceAssembler.cs` (solo riferimenti ai record spostati), firma `ReceiptTranscription.ReadAsync` con osservatore opzionale per tile (`Action<int, AiReceiptLayout parsed, AiReceiptLayout refined>?`), interfaccia `IExtractionDiagnostics` con implementazione no-op. Contratti congelati: §3 campi, `AmountAssociation` (stringa), codici anomalia `AmountAssociationConflict`, `EconomicRowAsNote`, `TileMergeConflict`, warning `AmountAssociationUnverified`, `AmountFromVisualRow`, `TotalFromAdjacentRow`, `TileReadDisagreement`. **Accettazione:** comportamento invariato, suite completa verde, golden di WP-F fase 0 verde.

### WP-F fase 0 — EV06a golden nativo (Luna high), in parallelo a EV00
File: `tests/bBasket.Api.Tests/Extraction/NativeLayoutGoldenTests.cs` + golden in `tests/bBasket.Api.Tests/Extraction/Golden/*.json` (solo fixture sintetiche esistenti). Catturato su `ead6832` senza modifiche di produzione.

### WP-A — EV01 evidenza canonica (Sol high)
- File: `Extraction/ReceiptEvidence.cs` (builder), `Extraction/ReceiptLayoutJsonReader.cs`, `Extraction/ReceiptBoxRefiner.cs` (solo conservazione `RawBox`), `Extraction/ReceiptExtractionWireMapper.cs`, `Ai/Schemas/receipt-layout-json-v1.json` (invariato salvo necessità; nessun cambio di contratto del trascrittore), test `ReceiptLayoutJsonTests.cs`, `ReceiptBoxRefinerTests.cs`, nuovo `ReceiptEvidenceTests.cs`.
- Interfacce: `ReceiptEvidence.Build(AiReceiptLayout, EvidenceProvenance) → Evidence?` (null oltre `MaxTokens`), chiamato da `Prepare`.
- Accettazione: R1 (testo canonico, celle, coordinate raw/raffinate, provenienza, conflitti persistiti nel checkpoint e rileggibili; checkpoint vecchi leggibili); D1/D2 chiusi (scenari H1/H1T: 0 importi persi con oracolo in entrambe le modalità); golden nativo invariato (R9).
- Rischi: `Normalize` del lettore JSON vs nativo; righe con celle vuote; `TranscriberText` contenente importi assenti dalle celle (conflitto, non scelta).

### WP-B — EV02 validazione spaziale, recupero, note, prompt v6 (Sol high; review Astra)
- File: `Extraction/ReceiptReferenceAssembler.cs`, nuovo `Extraction/ReceiptSpatialRules.cs`, `Ai/AiContracts.cs` (voce v6, default invariato), `Ai/Schemas/receipt-interpret-v6.json`, test `ReceiptReferenceAssemblerTests.cs`, nuovo `ReceiptSpatialAssociationTests.cs`, `AiHarnessTests.cs` (solo snapshot v6).
- Accettazione: R2/R3 (§4-§5: rotazione di una riga → `Conflict` per ogni riga con importo null e anomalia, anche con ledger quadrato; `Estimated` ambiguo → `Unverified`, mai `Verified` né `Conflict`; quantità/IVA fuori riga scartate); R4 (§6: sconto come Note → anomalia, mai annotazione); R6 (Total con etichetta e importo separati recuperato su stessa riga o adiacente, altrimenti anomalia; test H4/H4C/H4CN); D3 (`amount: null` recuperato solo su riga visiva verificata); conflitti di riga/tile (§3, §7) convertiti in anomalie; nessuna regola per insegna.
- Rischi: falsi conflitti su layout a due righe per articolo (coperti da `Stacked`); scontrini multi-colonna; costo del prompt v6 (misura); interazione con `CitedAmount` e con il pagamento in sezione dettaglio.

### WP-C — EV03 fusione tile (Sol high)
- File: `Extraction/ReceiptExtractionTiles.cs` (`Merge`, `SamePlace`, `ReadAsync` mantiene l'osservatore), test `ReceiptTranscriptionTests.cs`.
- Accettazione: R5 (§7: H5D0 → riga presente una sola volta, conflitto e layout incompleto; nessun caso «entrambe scartate» o «entrambe tenute» senza conflitto; H5C/H5D invariati).
- Rischi: righe vuote e boxless nell'overlap (regola esistente `MayLieInOverlap` invariata); ordine finale stabile.

### WP-D — EV04 gating mercato e stato per riga (Sol high; review Astra su sicurezza dati condivisi)
- File: `bBasket.Domain/Pricing/PricePublicationPolicy.cs`, `bBasket.Api/Market/PriceProjection.cs`, `Persistence/ReceiptRecords.cs`, `Persistence/ReceiptModel.cs`, nuova migrazione `EvAmountAssociation`, `Extraction/ReceiptExtractionMapper.cs` (stato riga, nuove anomalie collegate alla riga), percorso di salvataggio righe bozza e pubblicazione (copia campo; modifica importo → `Manual`), DTO `ReceiptLineView` (`amountAssociation`), endpoint di attestazione riga, OpenAPI + client rigenerato, test `ReceiptPublicationTests.cs`, `MarketTests`/policy tests esistenti, nuovo `PriceGatingTests.cs`.
- Accettazione: R8 (riga `Conflict`/`Unverified` non diventa mai osservazione globale senza attestazione o modifica; `NotAssessed` storico invariato; ritiro/riattivazione idempotenti; nessun doppio sorgente per identità di riga al cambio di regola); R3 (conflitto blocca la conferma ordinaria tramite anomalia).
- Rischi: gestione del cambio `RuleVersion` (indice unico `workspace_id, revision_id, line_identity_id, rule_version`: verificare che backfill/rivalutazione non creino un secondo sorgente pubblicato); lock order di `PriceProjection` invariato.

### WP-E — EV05 modalità diagnostica (Sol high; review sicurezza Astra)
- File: nuova cartella `Infrastructure/Diagnostics/*` (opzioni, sink su `IObjectStorage`, purge Quartz, record/tabella), `Ai/AiHarness.cs` (solo osservatore della risposta grezza quando abilitato), `Extraction/ReceiptExtractorStage.cs` (`HarnessReceiptExtractor`: cattura per tile/segmento via osservatori), nuova migrazione `EvExtractionDiagnostics` (dopo D), nuovo `bBasket.Api/Receipts/ExtractionDiagnosticsEndpoints.cs` + una riga di registrazione, `docs/runbooks/operations.md` (sezione retention/abilitazione), esempio `ai.env`/appsettings senza valori segreti, test nuovo `ExtractionDiagnosticsTests.cs`.
- Accettazione: R10 (default spento: nessun oggetto né riga creati; acceso: artefatti completi per ogni fase; 403 senza capability o fuori workspace; 404 dopo TTL; purge elimina oggetti e righe; nessun contenuto nei log; nessuna chiave/header negli artefatti; limite byte rispettato con marcatura `Truncated`).
- Rischi: volume dati; concorrenza con retry del job (artefatti per tentativo, chiave con `attempt`); backup che contiene artefatti oltre TTL (documentare).

### WP-G — EV07 UI revisione (Terra medium)
- File: `src/frontend/src/app/receipts/receipt-detail.ts` (+ template/stili collegati): etichette italiane dei nuovi codici/motivi, badge «importo da verificare» per `Unverified`/`Conflict`, azione di attestazione, nessuna UI diagnostica (Decisione D7). Verifica browser desktop e mobile, tema chiaro/scuro.
- Accettazione: anomalie nuove leggibili e collegate alla riga; attestazione chiama l'endpoint di WP-D con ETag/If-Match esistente.

### WP-F — EV06b matrice di regressione (Sol medium)
- File: `tests/bBasket.Api.Tests/Extraction/AmountMatrix/{SyntheticReceipt.cs, TranscriberAnswers.cs, OracleInterpreter.cs, AmountMatrixTests.cs, Expectations.cs}`.
- Contenuto: porta dei 16 scenari × 2 modalità oracolo (`both`, `desc`) dell'harness offline + i 3 casi personalizzati (null-amount, prezzi ruotati, sconto come Note) + casi nativi; fixture **interamente nuove** (descrizioni neutre «ARTICOLO A…», importi ricalcolati, intestazione fittizia, nessun valore dello scontrino reale né del suo totale), rendering SkiaSharp con font di default (CI Linux), `FakeAiProvider`, nessuna rete; aspettative post-fix: 0 importi persi in silenzio, ogni perdita residua come anomalia/incompletezza nominata.
- Sequenza: fixture/oracolo in fase 1 (usabili dai test dei WP), matrice attivata in fase 2 dopo A-C-B.
- Accettazione: R7 (32+3 casi verdi, eseguibili con `dotnet test --filter AmountMatrix`); revisione di sanitizzazione del diff (nessun dato personale).

### Migrazioni e API

| Cambio | WP | Tipo |
|---|---|---|
| Campi additivi del checkpoint jsonb | A | nessuna migrazione |
| `receipt_line_versions.amount_association` + check | D | migrazione additiva, default per storico |
| `processing.receipt_extraction_diagnostics` | E | migrazione additiva |
| `ReceiptLineView.amountAssociation`, endpoint attestazione | D | OpenAPI additiva |
| Codici anomalia nuovi (stringhe) | B, C | nessun cambio di schema, solo etichette UI |
| Endpoint diagnostica | E | OpenAPI additiva, solo admin |

### Test di chiusura epic
`dotnet build`, suite `tests/bBasket.Api.Tests` completa (Postgres effimero come da WORKFLOW), `--filter AmountMatrix`, golden nativo, frontend `npm test`/build, browser desktop+mobile per WP-G. Live: nessuna inferenza senza autorizzazione esplicita; per v6 serve replay autorizzato (D3).

## 13. Decisioni

**Esito del committente (3 dicembre 2026):** D1 numerazione ADR-36 adottata; **D2 approvata** (righe `Unverified` escluse dal mercato senza attestazione); D3 invariata (v6 implementato ma non default senza replay/live smoke autorizzato); **D4 approvata** (storico `NotAssessed`, nessun ritiro); **D5 approvata** (`AiConfigurationAdmin` + appartenenza al workspace, audit); **D6: senza cifratura applicativa** (storage privato del workspace, TTL, stessa protezione degli originali); **D7 approvata** (nessuna UI diagnostica, solo API).

### Richiedono approvazione del committente (scope/architettura/sicurezza)
- **D1 Numerazione:** ADR-35 risulta riservato a OR10 punto 3; questa proposta usa ADR-36.
- **D2 Gating mercato** (§8): righe `Unverified` (box assenti o ambigui) restano private finché il proprietario non attesta o modifica l'importo. Impatto: con trascrittori senza box affidabili molte righe non arrivano al mercato automaticamente (ADR-20 resta valido per righe verificate). Alternativa: bloccare solo `Conflict`.
- **D3 Prompt v6 come default:** richiede un replay/live smoke autorizzato (Sparky e/o OpenRouter, costo cloud) prima di sostituire v5; senza autorizzazione v6 resta implementato ma non attivo.
- **D4 Storico e regola di versione:** righe pubblicate prima di EV restano `NotAssessed` e conservano l'idoneità attuale (nessun ritiro retroattivo). Alternativa: rivalutarle come `Unverified` e ritirarle dal mercato.
- **D5 Accesso diagnostica:** `AiConfigurationAdmin` **e** appartenenza al workspace; nessun accesso dell'amministratore AI ai dati di altri workspace (ADR-21). Alternativa: accesso solo operatore via filesystem.
- **D6 Conservazione raw:** la diagnostica conserva risposte grezze dei modelli (contenuto privato) per al massimo `RetentionHours`; proposta senza cifratura applicativa (stessa protezione degli originali) oppure con Data Protection (costo: key ring necessario per leggere).
- **D7 Niente UI diagnostica** in questa epic (solo API admin); UI eventuale in seguito.

### Scelte tecniche reversibili (adottate nel piano)
Costanti di tolleranza `spatial-v1`; testo canonico = celle unite; token non persistiti; recupero `AmountFromVisualRow`/`TotalFromAdjacentRow` solo su evidenza verificata; regola di tie-break della fusione tile; job Quartz per il purge; limiti di default 72 h / 4 MiB; nomi di codici e file; collocazione dei test in `tests/bBasket.Api.Tests/Extraction/`.
