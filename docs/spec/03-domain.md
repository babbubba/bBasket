# 03 — Dominio e modello relazionale

## Invarianti
Un DB PostgreSQL con schemi catalog, pricing, personal, processing. Globali senza WorkspaceId di proprietà, stessi ID per tutti; dati personali workspace-scoped e mai FK a privati di altri tenant. Prezzi globali senza fonte personale pubblica. UUID, numeric/decimal (proposta denaro 18,4, totale fiscale EUR 2 decimali, quantità 18,6, normalizzato 24,10), mai float, null ≠ 0, ISO4217, UTC tecnico, date/ora locale e timezone IANA del negozio. CreatedAt, UpdatedAt, version token, status/source/evidence/audit. Modello logico; produrre ERD, mapping, check/index/FK e migration review prima di DDL.

## Schema catalog (globale)
| Entità | Campi essenziali e regole |
|---|---|
| RetailChain | id, nome canonico, paese, alias insegna; indice nome/paese |
| RetailerLegalEntity | id, legalName, country, VAT normalizzata nullable; unique paese+VAT nota |
| Store | id, chainId, legalEntityId nullable, storeCode nullable, address/city/postcode/country/timezone; code verificato unique per chain; indirizzi simili solo candidati |
| Brand | id, nome, paese opzionale, alias; brand nullable, non dedurre da insegna |
| MerchandiseCategory | id, parentId, nome/slug, status; no cicli, unicità normalizzata fratelli |
| MerchandiseProduct | id, categoryId, canonicalName, sinonimi, preferredComparisonBasis, status; es. Pomodori pelati, non una categoria generica |
| CommercialProduct | id, merchandiseProductId nullable, brandId nullable, canonicalName, variant, status, redirectId nullable; SKU/variante, non fondere marche |
| ProductFormat | id, productId, version, netQuantity/unit, drainedQuantity/unit nullable, packCount/quantityPerPiece nullable, saleUnit, validFrom/To, status; immutable dopo uso salvo revisione esplicita |
| ProductIdentifier | id, productId/formatId, GTIN normalizzato, kind, status, validity; check digit, unique attivo se verificato, codice esercente distinto |
| GlobalReceiptAlias | id, chainId, storeId nullable, printedCode nullable, rawExample sanitizzato, normalizedText, normalizerVersion, productId, formatId nullable, status, validFrom/To, version; indice scope/code/text/time, collisioni esplicite |
| NutritionProfile | id, productId, formatId nullable, baseQuantity/unit, portionSize nullable, version/status/validity/sourceKind |
| NutritionValue | id, profileId, nutrientCode, value nullable, unit, qualifier, originalText sanitizzato; unique profilo/codice/unità coerente |

Solo globali approvati: no record provvisori pubblici contenenti dati personali. Proposte private con ID; acquisto può essere confermato con articolo irrisolto, ma escluso dal mercato. Curatore approva e crea/riusa ID globale, collega righe compatibili con controllo versione.

## Schema personal (privato)
| Entità | Campi essenziali |
|---|---|
| Workspace | id, name, status; uno reale, due in test; membership futura |
| Receipt | id, workspaceId, storeId nullable, printedMerchantSnapshot, documentNumber, localDate/time/timezone, currency, declaredTotal/taxTotal nullable, status, reconciliationStatus, currentRevision, confirmedAt |
| ReceiptImage | id, workspaceId, receiptId, storageKey, sha256, mime/bytes/width/height, pageIndex, original/derived, originalId |
| ReceiptLine | id, workspaceId, receiptId, sequence, rawText, kind, printedCode, page/evidence, productId/formatId/proposalId nullable, quantity, saleUnit, printedUnitPrice, computedUnitPrice, printedAmount, netAmount, vatRate, formatSnapshot, resolutionVersion, source/status |
| ReceiptAdjustment | id, workspaceId, receiptId, lineId nullable, kind, signedAmount, rawText, alreadyIncluded, general/personal/unknown, source |
| ReceiptPayment | id, workspaceId, receiptId, kind, appliedAmount, tendered/change nullable, rawText sanitizzato; no PAN/token carta |
| ReceiptRevision | id, workspaceId, receiptId, revisionNo, actor/time/reason, immutable snapshot/delta; unique receipt+revision; line ID stabile |
| PrivateAliasOverride | id, workspaceId, chainId/storeId/code/text, productId/formatId, validity/status; solo correzioni private |
| NutritionCapture | id, workspaceId, productId/proposalId, formatId, draft/status/jobId |
| NutritionImage | id, workspaceId, captureId, storageKey/hash/MIME/bytes/pixels |
| PriceObservationSource | id, workspaceId, receiptLineId, receiptRevisionId, observationId nullable, sourceState, authorization, eligibilityReason, timestamp; unique evento/revisione, massimo fonte attiva per riga/contribuzione |

## Schema pricing (globale)
PriceObservation: id, productId, formatId nullable, storeId, localDay, currency, saleUnit, observedUnitPrice, regularPrice nullable, normalizedPrice nullable, normalizationBasis, formatSnapshot, promotionKind, qualityStatus, active/withdrawn, createdAt. Nessun workspace/user/receipt/ora esatta/note personali. Indici prodotto/data, negozio/data, formato/base. Una osservazione per contributo idempotente; aggregare righe equivalenti solo esplicitamente senza perdere originali. Fonti private accessibili solo autorizzati. Vedi spec 06 per policy di visibilità.

## Processing
ProcessingJob (02), ExtractionRun (workspaceId, job/target, specialist/provider/model, prompt/schema versions, attempt/correlationId, raw reference protetta, parsed output, duration/status/errors/token metrics), ExtractionStep checkpoint, CatalogProposal (workspaceId, targetType, payload tipizzato, source, status, expectedGlobalVersion, reason/reviewer, timestamps), AuditEvent (scope global/private, workspaceId se privato, entity/id/action/actor/correlation/delta sanitizzato). Audit curatore non pubblico. Stati Proposed/Verified/Conflicting/Rejected/Deprecated. Unique identità verificata, optimistic concurrency, conflitto non sovrascrive. Merge transazionale con redirect stabile e riferimenti sicuri; no hard delete storia.

## Risoluzione (R-05/R-06/R-07)
1. Store: codice verificato e scope chain, oppure indirizzo coerente; partita IVA non identifica store. Incerto = candidati, conservare snapshot.
2. Normalizzatore versionato Unicode NFKC/casefold invariant/spazi/punteggiatura; conservare cifre, separatori decimali, unità, segnali formato. Originale intatto.
3. GTIN/codice esercente verificato + scope data/retailer/store; conflitti tra identificatori fermano auto-match. Override privato solo nel proprio workspace, incompatibilità da rivedere.
4. Alias univoco verificato valido alla data: store-specific prima di chain-specific; collisioni, generico reparto, formato incompatibile = review. Prodotto certo/formato incerto → link prodotto, formato null. Alias non garantisce confezione invariata.
5. Fuzzy pg_trgm + filtri e top K parametrizzato; solo proposte. Resolver seleziona ID nella whitelist candidata oppure New/Ambiguous/Unknown. Classifier solo non classificati; categoria ≠ prodotto merceologico ≠ articolo ≠ alias. Curatore approva; nessun fine-tuning implicito.
6. Formato ignoto → dato nuovo verificato: anteprima righe compatibili, ricalcolo, selezione esplicita, revisione e fonti aggiornate. 400 g → 380 g nuova versione/SKU se identità cambiata, validità alias precedente chiusa, nessuna modifica automatica del passato. Riclassificazione auditabile; default proposto tassonomia corrente per filtri, mantenere mapping storico. Conferma/rettifica expected revision+reason, 409/412 stale. Test concorrenza e rollback. Line ID stabile per lotti futuri, no implementazione dispensa.
