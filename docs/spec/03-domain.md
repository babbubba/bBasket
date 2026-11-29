# 03 — Dominio e modello relazionale

## Invarianti
Un DB PostgreSQL con schemi catalog, pricing, personal, processing. Globali senza WorkspaceId di proprietà, stessi ID per tutti; dati personali workspace-scoped e mai FK a privati di altri tenant. Prezzi globali senza fonte personale pubblica. UUID, numeric/decimal, mai float; denaro/unit price alta precisione (proposta 18,4), quantità 18,6, normalizzato 24,10; totale fiscale EUR 2 decimali. API/AI decimal string invariant, calcolo server-side. Regola rounding in 04; scale definitive M0. Null ≠ 0, ISO4217; UTC tecnico distinto da data/ora stampata locale, timezone IANA con provenienza nullable se store ignoto. CreatedAt, UpdatedAt, version token, status/source/evidence/audit. Modello logico; produrre ERD, mapping, check/index/FK e migration review prima di DDL.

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
| ProductIdentifier | id, productId, formatId nullable, GTIN normalizzato, status, validity; check digit, unique attivo se verificato |
| RetailerProductCode | id, chainId, storeId nullable, printedCode, productId/formatId, validity/status; codice esercente non è GTIN, scope esplicito |
| GlobalReceiptAlias | id, chainId, storeId nullable, printedCode nullable, rawExample sanitizzato, normalizedText, normalizerVersion, productId, formatId nullable, status, validFrom/To, version; indice scope/code/text/time, collisioni esplicite |
| NutritionProfile | id, productId, formatId nullable, version/status/validity/sourceKind; profilo verificato versionato |
| NutritionBasis | id, profileId, basisKind (Per100g/Per100ml/Portion), baseQuantity/unit nullable se non dichiarata, label; più colonne per profilo |
| NutritionValue | id, basisId, nutrientCode, value/bound nullable, unit, qualifier, originalText sanitizzato; unique basis/codice/unità coerente |

Solo globali approvati: no record provvisori pubblici contenenti dati personali. Proposte private con ID; acquisto può essere confermato con articolo irrisolto, ma escluso dal mercato. Curatore approva bundle e crea/riusa ID globale, mappa proposal→canonical ID/versione, non modifica automaticamente revisioni pubblicate. Proposte private riutilizzabili nello stesso workspace; vedi lifecycle sotto. Vincoli compositi productId/formatId e chainId/storeId impediscono riferimenti incrociati; validità verificata e collisioni esplicite, non forzare unique sul solo testo. Store può cambiare gestore: snapshot merchant storico, eventuale storico legal entity se richiesto. Seed tassonomia minimo versionato IT (Alimentari/Conserve/Pomodori pelati, non alimentari), sinonimi, merge auditato e niente auto-create AI.

## Schema personal (privato)
| Entità | Campi essenziali |
|---|---|
| ActorAccount / WorkspaceAccess | principalId stabile, workspaceId, role/status; provisioning privato, no signup; mapping server-side |
| Workspace | id, name, status; uno reale, due in test |
| Receipt | id, workspaceId, publishedRevisionId nullable, workingDraftId nullable, documentStatus (Unpublished/Active/Voided), concurrency token, createdAt |
| ReceiptDraft | id, workspaceId, receiptId, basePublishedRevisionId nullable, version, status (Draft/Processing/NeedsReview/Failed/Cancelled), merchantSnapshot/store/date/time/timezone/currency/declaredTotal/tax, raw extraction refs |
| ReceiptRevision | id, workspaceId, receiptId, revisionNo, actor/time/reason, immutable header snapshot e children, reconciliationStatus (Reconciled/Discrepancy), previousRevisionId; unique receipt+revision |
| ReceiptLineIdentity | id, workspaceId, receiptId, createdAt; identificativo stabile della riga acquisto |
| ReceiptLineVersion | id, workspaceId, lineIdentityId, receiptId, draftId XOR revisionId, sequence, rawText/evidence, kind, printedCode, productId/formatId/proposalId nullable, quantity/saleUnit, printedUnitPrice, computedUnitPrice, printedAmount, netAmount, vatRate, formatSnapshot, resolutionVersion |
| ReceiptLineLineage | oldLineIdentityId,newLineIdentityId, revisionId, relation split/merge/replacement, reason; tombstone implicita se riga assente nuova revisione |
| ReceiptImage | id, workspaceId, receiptId, storageKey, sha256, mime/bytes/width/height, pageIndex, original/derived, originalId; draft/revision evidence links |
| RawPrintedFragment | id, workspaceId, draftId XOR revisionId, page/order/text/evidence, printed kind, immutable in published revision; fonte probatoria |
| ReceiptEconomicComponent | id, workspaceId, draftId XOR revisionId, sourceFragmentId, optional lineVersionId, kind Base/Discount/Return/Deposit/Service/Rounding, signedAmount nullable, inclusion Counted/IncludedInOther/Unknown, parentComponentId nullable, attribution general/personal/unknown, reason; unico ledger canonico |
| ReceiptPayment | id, workspaceId, draftId XOR revisionId, kind, appliedAmount, tendered/change nullable, rawText sanitizzato; no PAN/token carta |
| PrivateAliasOverride | id, workspaceId, chainId/storeId/code/text, productId/formatId/proposalId, validity/status; solo correzioni private |
| NutritionCapture / NutritionImage | id, workspaceId, productId/proposalId, formatId, draft/status/jobId; storage key/hash/MIME/bytes/pixels per foto; fonte profilo privata |
| ContributionAuthorization | id, workspaceId, contributionType (catalog/alias/nutrition/price), status, actor/time/reason/version; default non autorizzato |
| CatalogContributionSource | workspaceId, proposalId, approvedCanonicalType/Id/version, authorized scope, status, private evidence reference; non esposto in global DTO |
| PriceObservationSource | id, workspaceId, receiptId, lineIdentityId, receiptRevisionId, lineVersionId, observationId nullable, authorizationVersion, state PendingIdentity/PendingAuthorization/PendingReview/Published/Withdrawn/Ineligible, reason, timestamp; unique source revision/rule, massimo fonte attiva per riga/contribuzione |

Composite FK garantiscono stesso workspace, receipt e parent draft/revision; XOR dove richiesto, row version in ogni mutazione. Le righe di bozza sono mutabili con expected version; revisioni/children immutabili, non solo JSON delta opaco. Il dettaglio storico personale legge esclusivamente publishedRevisionId di documenti Active (discrepanze visibili ma fuori mercato); la bozza può fallire/cancellarsi senza alterarlo. Conferma blocca/checka receipt e draft version + basePublishedRevisionId, pubblica nuova revisione e aggiorna pointer in una transazione. Revoca/void con audit e ritiro fonti; nessun hard delete storico implicito. LineIdentity conservata soltanto per stessa riga logica con mapping verificato, non per posizione; split/merge/replace nuovi ID con lineage, no reuso arbitrario. Futuri lotti puntano a identità+revisione di origine. Dettagli contabili in 04. ERD e FK fisici da validare M0, migrazioni additive.

## Schema pricing (globale)
PriceObservation: id, productId, formatId nullable, storeId, localDay, currency, saleQuantity/saleUnit, printedUnitPrice nullable, regularPrice nullable, marketComparableAmount, attributionStatus, promotionKind, normalizedPrice nullable, normalizationBasis typed, physicalTotalQuantity/unit nullable, formatSnapshot (net/drained/pack), derivationRuleVersion, qualityStatus, active/withdrawn, createdAt interno. Nessun workspace/user/receipt/ora acquisto esatta/note personali; createdAt interno non esposto. DTO mercato allowlist, mai source ID. Source FK private verso observation, mai inversa pubblica. Indici prodotto/data, negozio/data, formato/base. Una osservazione per contributo idempotente; aggregare righe equivalenti solo esplicitamente senza perdere originali. Fonti private accessibili solo autorizzati. Vedi spec 06 per policy di visibilità.

## Processing
ProcessingJob (02), ExtractionRun (workspaceId, job/target, specialist/provider/model, prompt/schema versions, attempt/correlationId, raw reference protetta, parsed output, duration/status/errors/token metrics), ExtractionStep checkpoint, CatalogProposal (workspaceId, bundleId, targetType, payload tipizzato, source, status, expectedGlobalVersion, approvedCanonicalId/version nullable, reason/reviewer, timestamps), AuditEvent (scope global/private, workspaceId se privato, entity/id/action/actor/correlation/delta sanitizzato). Audit curatore non pubblico. Stati Proposed/Verified/Conflicting/Rejected/Deprecated. Unique identità verificata, optimistic concurrency, conflitto non sovrascrive. Merge transazionale con redirect stabile e riferimenti sicuri; no hard delete storia.

## Risoluzione (R-05/R-06/R-07)
1. Store: codice verificato e scope chain, oppure indirizzo coerente; partita IVA non identifica store. Incerto = candidati, conservare snapshot.
2. Normalizzatore versionato Unicode NFKC/casefold invariant/spazi/punteggiatura; conservare cifre, separatori decimali, unità, segnali formato. Originale intatto.
3. GTIN/codice esercente verificato + scope data/retailer/store; conflitti tra identificatori fermano auto-match. Override privato solo nel proprio workspace, incompatibilità da rivedere; proposta privata riutilizzabile ma non globale.
4. Alias verificato, univoco, discriminante sufficiente e valido alla data: store-specific prima di chain-specific; se i livelli o altri identificatori confliggono, review; testo generico sempre candidato. Formato incompatibile/ignoto → formato null/review. Salvare motivo, policy/normalizer version, evidenza. Alias non garantisce confezione invariata; se cambiamento non stampato non è rilevabile automaticamente. UI correzione rapida/formato cambiato.
5. Fuzzy pg_trgm + filtri e top K parametrizzato; solo proposte. Resolver seleziona ID nella whitelist candidata oppure New/Ambiguous/Unknown. Classifier solo non classificati; categoria ≠ prodotto merceologico ≠ articolo ≠ alias. Curatore approva; nessun fine-tuning implicito.
6. Formato ignoto → dato nuovo verificato: anteprima righe compatibili, ricalcolo, selezione esplicita, revisione e fonti aggiornate. 400 g → 380 g nuova versione/SKU se identità cambiata, validità alias precedente chiusa, nessuna modifica automatica del passato. Riclassificazione auditabile; default proposto tassonomia corrente per filtri, mantenere mapping storico. Conferma/rettifica expected revision+reason, 409/412 stale. Test concorrenza e rollback. Line ID stabile per lotti futuri, no implementazione dispensa.

## Lifecycle contributi (C-04, R-03/R-09)
1. Confirm acquisto anche con SKU/store irrisolto: record fonte privata PendingIdentity o PendingAuthorization, nessun prezzo globale. M2 supporta solo snapshot/contratto pending; M4 materializza mercato.
2. Proposta privata tipizzata, dedup/riuso nello stesso workspace; bundle con dipendenze marca→prodotto→formato→alias→merceologia. Operatore può inviare con autorizzazione esplicita per tipo; curatore può approvare atomicamente bundle o segnalare conflitto, ruolo verificato. Source/immagini private; solo campi allowlist sanitizzati globali. Approvazione idempotente expected proposal/global version, mapping canonico registrato, no modifica indiscriminata.
3. Per bozze ancora aperte link automatico solo se corrispondenza esatta alla proposta e versioni valide. Per revisioni pubblicate mostra anteprima righe compatibili e azione esplicita (anche bulk, non aprire ogni scontrino): pubblica nuova revisione non economica, mantiene ID, associa formato/evidenza, ricalcola solo prezzi derivati; ambigui restano pending. Nessuna modifica ad acquisti di altri workspace per approvazione di A; rivalutazione scoped e review autorizzata in ciascuno.
4. Rivalutazione idempotente su nuova revisione/approval, autorizzazione/revoca, correzione o annullamento: stati fonte coerenti, ritira fonte precedente, una fonte attiva per riga, crea/riusa osservazione verificata solo se eleggibile; nessuna osservazione attiva priva di fonte valida. Transazione DB con unique constraints, o job persistente/outbox se necessario esplicitamente. Retry replay senza duplicati; correzioni globali non cambiano snapshot passati senza nuova revisione autorizzata.
5. Contributi catalogo/alias/nutrizione hanno fonte privata e stato; revoca autorizzazione ritira pubblicabilità della fonte, se unica fonte verificata rivaluta con curatore (non cancellare identità storiche). Prezzi senza fonte valida ritirati automaticamente. Audit privato e minimizzazione. DTO globali non espongono actor, raw evidence, sourceId, private workspace, note o tempi esatti.
Acceptance: A conferma ignoto, arricchisce, approva bundle, seleziona righe compatibili; B legge stesso SKU/alias/mercato senza fonte personale, non può leggere A; ripeti approval/retry e rettifica 400→380, revoca/void, nessun doppio prezzo. Vedi 06.
