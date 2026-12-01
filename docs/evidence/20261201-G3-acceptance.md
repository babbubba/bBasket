# Evidenza G3 — test di accettazione A/B (provider AI fake)

Data: 2026-12-01 | Branch `feature/g3-acceptance` (da `dev` @1420430) | Dati solo sintetici, nessuna foto reale, nessun modello live.

Testo gate (08-quality-release.md): A ignoto -> enrich/authorize/curate -> alias verificato discriminante con 400 g; B scansiona lo stesso alias senza peso stampato e recupera 400 g, nessuna chiamata resolver/classifier testuale se classificato; provenienza VerifiedAlias, non OCR; 380 g incompatibile -> review, acquisto vecchio invariato.

## Test
`tests/bBasket.Api.Tests/G3AcceptanceTests.cs`, collezione `IdentityDatabase` (PostgreSQL 18.7 locale, host ASP.NET reale, login con cookie + CSRF, job Quartz reale, AliasResolver/ProductResolver/MerchandiseClassifier reali). Falsi: solo il runner del modello di estrazione (fixture layout) e i runner dei due specialisti di testo (contatori per workspace). Ogni passo e' un assert dello stesso test; due workspace ordinari distinti (A, B), curatore `AccountB`.

| # | Passo | Assert principali | Esito |
|---|---|---|---|
| 1 | A elabora uno scontrino della catena X (negozio verificato da codice) con riga "POMOD.PEL.BIO ..." senza peso | resolver 1 chiamata, classifier 1 chiamata; riga `Unknown`, ProductId/FormatId null; review `resolution`: `proposal.name`, `merchandise.decision=Propose`, `needsReview`, store assegnato | PASS |
| 2 | `POST /catalog/proposals/from-line` (nome, marca, formato "400 g", merceologia "Pomodori pelati" dal seed); invio senza autorizzazione = 403; autorizza Catalog+Alias; submit; conferma scontrino con riga irrisolta | bundle = Brand+CommercialProduct+ProductFormat(400 g)+GlobalReceiptAlias con `chainId` = catena X; submit 403 poi 200; conferma 201 (attestazione copertura); price source solo `Pending*`, nessuna tabella di osservazioni di mercato | PASS |
| 3 | Il curatore legge la coda e approva | coda/revisione senza workspace, account, email, receipt/draft/job/line identity/revision di A; prodotto `Verified` con `merchandiseProductId` = Pomodori pelati (classificato), formato 400 g `Verified`, unico alias `Verified` (prodotto+formato 400 g); B legge gli stessi id, nessun `source`/`proposal` nei DTO globali | PASS |
| 4 | A: `relink-preview` poi `relink` bulk | riga `Linked`/`Ready`/selezionabile; nuova revisione n.2 `catalog-relink`, stessa `LineIdentityId`, product+format 400 g, `NetAmount`/`ComputedDue`/`DeclaredTotal` identici, vecchia revisione intatta (prodotto null); nessun claim di mercato | PASS |
| 5 | B elabora uno scontrino catena X con lo stesso testo, senza peso | riga product+format 400 g, `ResolutionSource=VerifiedAlias` (review: kind/provenance/formatSource `VerifiedAlias`), `needsReview=false`; `resolverCalls=0`, `classifierCalls=0`, `matchedLines=1`, `knownClassifiedSkipped=1`; contatori fake B 0/0; B riceve 403/404 su bundle, relink-preview, receipt, draft, revisione di A; non vede fonti/proposte di A | PASS |
| 6a | B: stesso alias con "380G" stampato | prodotto mantenuto, format null, `needsReview`, `FormatEvidenceConflict` | PASS |
| 6b | Il curatore aggiunge 380 g (validFrom 2026-12-01) con `supersedesFormatId` = 400 g | la revisione pubblicata di A resta 400 g (FormatId e quantita'); B, scontrino 2026-12-01 senza peso: prodotto, format null, `needsReview`, `FormatChanged`; con "380G" stampato: formato 380 g; scontrino del 2026-11-30: ancora 400 g | PASS |
| 7 | `CuratorMember` `contextual-approve` (propose+approve in una richiesta) | 200, `Approved`; audit due eventi `BundleSubmittedByCurator`, `BundleApproved`, stesso attore e stessa correlation | PASS |
| 8 | Nessun claim di mercato | price source sempre in stato `PendingIdentity/PendingAuthorization/PendingReview/Withdrawn`; `information_schema` contiene solo `price_observation_sources` (nessuna tabella di osservazioni/mercato in Slice 01) — verificato dopo la conferma e dopo il relink | PASS |
| 9 | Selezione modello admin | non duplicato: coperta da `AiConfigurationHttpTests.Admin_selection_is_private_validated_versioned_and_does_not_change_queued_job_pins` (PASS nella suite completa) | PASS (riferimento) |

## Conteggi invocazioni (specialisti di testo, per workspace)
| Workspace | Jobs | ProductResolver | MerchandiseClassifier |
|---|---|---|---|
| A | 1 (riga ignota) | 1 (batch di 1 riga) | 1 (1 elemento, proposta) |
| B | 5 (400 g, 380G, 12-01 senza peso, 12-01 380G, 11-30 di nuovo) | 0 | 0 |

## Bug di prodotto trovato dal test e corretto
`CatalogLinking.LineText` (usato da `from-line`, link automatico, relink e anteprima) restituiva tutti i frammenti stampati con gli importi ("POMOD.PEL.BIO 9,99"), mentre il routing T25 cerca gli alias con `ReceiptLineText.Resolution` (primo frammento senza gli importi della riga). L'alias creato da `from-line` conteneva il prezzo ("pomod pel bio ... 9,99") e non combaciava mai con lo scontrino successivo di B: B restava irrisolto. Correzione minima: `LineText` delega a `ReceiptLineText.Resolution(line) ?? ""` (`src/backend/bBasket.Api/Catalog/CatalogLinking.cs`). Nessun altro cambio di prodotto; gli altri test sul catalogo restano verdi.

## Comandi
| Comando | Exit | Esito |
|---|---|---|
| `run-tests.ps1 -Worktree ...bBasket-g3 -Filter FullyQualifiedName~G3AcceptanceTests` (da %TEMP%, SDK 10.0.403, PostgreSQL 18.7) | 0 | 2/2 |
| `run-tests.ps1 -Worktree ...bBasket-g3 -SkipRestore` (suite completa) | 0 | 242/242 (inclusi i 2 test G3) |
Prima della correzione il test G3 falliva al passo 5 (riga di B con ProductId null).

Nota ordine test: un test esistente (`CatalogProposalTests.Curator_proposes...`) legge tutte le proposte del workspace `CuratorMember` assumendo `payload.name` ovunque; il test contestuale G3 usa quindi un solo item Brand per non introdurre payload senza `name`.

## Fake vs live, limiti
- Fake: estrazione (fixture layout) e specialisti di testo; live vision/Qwen su Sparky e' verificata separatamente dal coordinatore e non e' coperta qui.
- Il test non e' un benchmark di modelli; il comportamento dei provider reali non e' dimostrato.
- La riga di A non ha peso stampato (variante "400G stampato" non coperta; il parser del formato e' coperto da `AliasResolverTests`/`ProductResolverTests`).
- A conferma con attestazione di copertura perche' il layout fixture dichiara copertura incompleta.
- Il relink della riga conferma `Linked` (link da `from-line` conservato alla conferma), non `AliasMatch`; l'`AliasMatch` e' coperto in `CatalogRelinkTests`.
- UI/APK, prezzi condivisi (G4), nutrizione (G5) e deploy Docker (G6) fuori ambito.
