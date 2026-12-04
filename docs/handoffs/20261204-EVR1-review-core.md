# Handoff EVR1 / EVR1 review fixes, core economico/spaziale / subagent

- Timestamp UTC: 2026-12-04T04:45Z
- Parent session ID / task packet path: sessione coordinatore EV; brief comune `EV-common-brief.md` (scratchpad del coordinatore) + task packet EVR1 e addendum A/B/Docker nel prompt
- Handoff file destination and transfer to coordinator (source + canonical path): `C:\source\repos\babbubba\bBasket-evR1\docs\handoffs\20261204-EVR1-review-core.md` (worktree evR1, non committato)
- Active lock paths / claimed UTC: nessun lock; ownership EVR1 (assembler, spatial rules, tiles, evidence, mapper/wire mapper, tipi Ai additivi, tests/bBasket.Api.Tests/Extraction/**) rilasciata alla consegna
- Autore/role (coordinator/subagent): subagent EVR1
- Requested / actual model ID and effort (Unknown if not exposed), profile, routing reason: actual `claude-opus-5-5`, effort Unknown
- Escalation (prior attempts, cause, next model) / delegation count: nessuna / 0
- Usage metrics if exposed: NOT AVAILABLE (una compaction di contesto durante il task)
- Branch/worktree, start HEAD, end HEAD (or uncommitted diff): `fix/ev-review-core` in `C:\source\repos\babbubba\bBasket-evR1`, start HEAD 9db7e55, end HEAD 9db7e55 + diff NON committato (20 file modificati, 3 nuovi; vedi Modifiche)
- Assigned task, R IDs, gate, owner: EVR1, finding delle review EV economica (REJECT) e architetturale relativi a core economico/spaziale, ADR-36; owner EVR1
- Stato proposto (DONE candidate / REVIEW / BLOCKED / INCOMPLETE): REVIEW (tutti i punti FIXED salvo M2 PARTIAL per scelta motivata e golden via refiner NOT DONE)
- Handoff precedenti consultati: 20261204-EV-review-economic.md, review architetturale EV, handoff EV02
- Spec/ADR e versione consultate: ADR-36, RECEIPT-EVIDENCE-PLAN §2-§13

## Scope e risultato
Non-scope rispettato: nessuna modifica a AiHarness, ReceiptExtractorStage, Diagnostics/**, Api/Receipts/**, PricePublicationPolicy, PriceProjection, runbook, TASKBOARD, LATEST, global.json, nuget.config. `ReceiptReferenceAssembler.MaxPromptBytes` lasciata invariata. Nessuna IA live/cloud, nessuna euristica per insegna/formato, solo fixture sintetiche.

Le sonde Probe1, 1b, 2, 3, 4, 5, 6 sono ora test veri in `ReceiptAmountIntegrityTests`. Prima delle correzioni tutti i nuovi test fallivano (26 su 45, exit 1), poi sono passati.

| Finding | Stato | Correzione / prova |
|---|---|---|
| B1a controlli spaziali su TUTTI i frammenti | FIXED | `Assess(..., strangers, amountOnly)`: per strangers si intendono le righe con contenuto non citate da nessun claim accettato. Prove: Probe1b, `A_stacked_amount_is_verified_only_below...` |
| B1b Stacked Verified solo senza testo/denaro estraneo sulla riga o in mezzo, token sotto una riga propria | FIXED | `ReceiptSpatialRules.Assess`, ramo stacked. Rischio residuo nei Rischi (1) |
| B1c claim con solo importo mai Verified; Conflict se la riga è di un altro claim o porta una descrizione non citata | FIXED | Probe1 |
| B1d stesso frammento citato da due claim Item/Discount | FIXED | Anomalia `AmountAssociationConflict/RowCitedByTwoEvents`, entrambi al massimo Unverified (Probe5). Anche quando il secondo evento viene scartato come `repeated` (DroppedEvent), la riga accettata che condivide il frammento è declassata: è il caso NEIGH della matrice |
| B1 testo non citato sulla riga di un importo accettato | FIXED | Riga sicuramente stessa e importo non sulla propria riga → anomalia `UncitedRow/UncitedTextOnAmountRow` (Probe4). Riga incerta o importo già sulla propria riga → solo warning `UncitedTextOnAmountRow` |
| M1/M4 conflitti economici di lettura declassano la riga | FIXED | `EconomicReadConflict`: TileEconomicDisagreement, TileRowDuplicated, AmountOnlyInText e TileReadDisagreement con denaro → al massimo Unverified (Probe2) |
| LinkedLine per TileMergeConflict/UncoveredAmount | FIXED | `ReceiptExtractionMapper.LinkedLine` (`Reading_conflict_anomalies_are_linked...`). PriceGatingTests (non-DB) verdi |
| m5 TextCellsDisagree senza differenza di importo | FIXED | Ora solo warning `TextCellsDisagree` |
| M2 Info che assorbono righe economiche | PARTIAL (scelta) | Anomalia `UncoveredAmount/EconomicRowAsInfo` per gli importi Info prima del totale (non settled, diversi dal subtotale) quando: (a) si annullano a vicenda (coppia ±x o somma zero, cioè la sonda Probe3, invisibile alla riconciliazione); oppure (b) un importo, o la loro somma, è pari allo scarto tra totale dichiarato e righe+rettifiche (la riga mancante). Un importo Info che non spiega nulla (punti fedeltà) resta informativo: così resta verde l'esistente `ReceiptReferenceAssemblerTests.Informational_and_repeated_total_lines_do_not_raise_uncovered_amounts`. Prove: Probe3, `An_informational_row_holding_exactly_the_missing_amount...`, matrice INFO |
| m1 AssociationOf fail-closed con evidenza EV | FIXED | `AssociationOf(claim, assessed)`: con `SpatialRule` presente, null/NotAssessed → Unverified; i legacy restano NotAssessed (teoria nei test) |
| m2 Total recuperato dalla riga adiacente non vale come evidenza | FIXED | Con TotalFromAdjacentRow le righe sono al massimo Unverified. In più il footer letto per colonne (etichetta preceduta da altra etichetta e valore seguito da un altro valore solitario) non dà il recupero (Probe6) |
| M1 arch ricalibrazione spatial-v2 | FIXED | Version `spatial-v2`; tolleranze Refined 0,10, Detected 0,15, Estimated 0,50. Slack di coppia = massimo per Refined/Detected, somma se un box è Estimated o di qualità ignota. `ReceiptSpatialCalibrationTests`: rumore del 10% → stessa riga, righe contigue o sovrapposte del 10% → distinte, Estimated conservativo |
| M1 arch versione registrata una volta per segmento | FIXED | Campo additivo `SpatialRule` su `AiReceiptExtraction` (JsonIgnore se null) e su `AiReceiptWireExtraction`; il wire mapper lo propaga nel checkpoint |
| m2 arch SameVisualRow unificato | FIXED | La funzione locale è stata rimossa; ora si usa `ReceiptSpatialRules.NominalSameRow` |
| M2 arch test nativo Refined a passo realistico | FIXED | Multiriga Refined (h .018, passo .024) → Verified; Estimated (h .024) → Unverified |
| M2 arch golden attraverso il refiner con provenance | NOT DONE | Richiede estendere la fixture golden con una provenance e un'immagine renderizzata: rinviato, vedi Ripresa |
| m1 arch fusione tile con ReceiptEvidence.Read | FIXED | `Money()`: multiset ordinato dei valori money, segni inclusi ("1,00-" = "-1,00" ≠ "1,00"); regex privata rimossa |
| m7 disallineamento tile | FIXED | Regola di salvataggio: una lettura scartata è salvata (e il layout marcato incomplete) se nessuna lettura dell'altra tile che la sovrappone è nella stessa posizione o ha lo stesso testo (teoria 0.40/0.45/0.49 riga) |
| Addendum A: stessa riga TableRow contro box Text, importi identici | FIXED | Le letture della stessa posizione su un lato sono confrontate come un'unica riga (`ResolveGroups`): sopravvive un lato intero, l'importo resta una sola volta. Economico solo se il multiset monetario differisce, altrimenti TileReadDisagreement o nessun conflitto se i testi uniti coincidono. Prove: teoria (956,964)/(964,956)/(966,958) e caso con importi diversi ancora economico |
| Addendum B: tender citato (voucher 10,00 + contanti = totale) | FIXED | Era il caso "falso positivo da tender citato"? NO. La causa sul codice originale: il voucher veniva letto come secondo `Tendered` → DroppedEvent/DuplicateEvent, e l'importo con la sola etichetta citata non veniva recuperato con la calibrazione spatial-v1 rumorosa → UncoveredPrintedAmount. Correzioni: un `Tendered` con etichetta di un metodo non contante è un pagamento applicato (warning `TenderReadAsPayment`), più la ricalibrazione. Test `Two_cited_tenders_summing_to_the_total...`: con entrambi citati nessun UncoveredAmount; con il tender non citato UncoveredAmount "10,00" è corretto |
| Matrice: oracolo che sbaglia | FIXED | Nuovi `OracleQuirk` e scenari custom: SKIP (riga saltata), HDR (intestazione come Item con il primo prezzo), INFO (Item come Info), DUP/DUPS (doppia citazione), NEIGH/NEIGHS (importo della riga vicina). Tutti PASS, nessun lost/mis/dup silenzioso |
| Matrice: IsForeign per Total e pagamento | FIXED | Un Total o un pagamento preso da un'altra riga stampata → Mis |
| Matrice: H5D Unverified sulla riga contesa | FIXED | `The_row_the_tiles_disagree_on_is_never_verified`: TONNO mai Verified in H5D/H5D0, entrambe le modalità |
| Matrice: invariante "ogni importo Verified è sulla propria riga stampata" | FIXED | `Every_verified_amount_is_on_its_own_printed_row` su tutti i 52 esperimenti (26 scenari x 2 modalità). Ha trovato il bug NEIGH/both (YOGURT Verified con 3,18 di RISO), poi corretto (vedi B1d) |
| Matrice: P.IVA | FIXED | 09876543217 (checksum valido) sostituita con 09876543210 (checksum NON valido) |
| Test di pipeline senza DB | FIXED | `A_misassociated_line_is_not_eligible_for_the_market...`: Assemble → wire mapper → ReceiptExtractionMapper (eligibility) → PricePublicationPolicy.Decide. ALFA Published; BETA PendingReview AmountAssociationUnverified; il legacy resta NotAssessed |

Casi nativi Verified/Unverified (spatial-v2):
- Golden: CRACKER (riga singola full-text) Verified; FORMAGGIO e SALUME (multiriga con box Estimated) Unverified; righe singole full-text degli altri golden Verified, nessun cambio di AmountAssociation.
- Calibrazione: multiriga Refined → Verified; Estimated → Unverified; prezzo in colonna separata con rumore del 10% (Refined/Detected) → Verified con recupero dell'importo mancante.

## Modifiche
- `src/backend/bBasket.Infrastructure/Extraction/ReceiptSpatialRules.cs`:
  - spatial-v2, `Band.Conservative`, `NominalSameRow`;
  - `Assess` con strangers e amountOnly; doc riscritta.
- `src/backend/bBasket.Infrastructure/Extraction/ReceiptReferenceAssembler.cs`:
  - `Claim.Shared` e rilevamento della doppia citazione (anche sui repeated scartati);
  - `EconomicReadConflict`, declassamenti, `Check` con strangers/amountOnly, `HasOwnText`;
  - case `Tendered` etichettato, `totalGuessed`, rifiuto del totale letto per colonne in `RowAmount`;
  - regola Info M2, UncitedRow anomalia/warning, `NominalSameRow`, `SpatialRule` nel risultato.
- `src/backend/bBasket.Infrastructure/Extraction/ReceiptExtractionTiles.cs`: `ResolveGroups`, `Closer`, `Joined`, `Money` (via ReceiptEvidence.Read), nuova regola di salvataggio, using Regex rimosso.
- `src/backend/bBasket.Infrastructure/Extraction/ReceiptExtractionMapper.cs`: LinkedLine (TileMergeConflict/UncoveredAmount), `AssociationOf(claim, assessed)`.
- `src/backend/bBasket.Infrastructure/Extraction/ReceiptExtractionWireMapper.cs`: propaga `SpatialRule`.
- `src/backend/bBasket.Infrastructure/Ai/AiTypes.cs` (solo additivo):
  - `AiReceiptExtraction.SpatialRule` (opzionale, JsonIgnore se null);
  - `ReceiptAnomalyReasons`: RowCitedByTwoEvents, UncitedTextOnAmountRow, EconomicRowAsInfo;
  - `ReceiptExtractionWarnings`: TextCellsDisagree, UncitedTextOnAmountRow.
- `src/backend/bBasket.Infrastructure/Ai/AiReceiptWireTypes.cs`: `AiReceiptWireExtraction.SpatialRule` (additivo).
- Test nuovi:
  - `tests/bBasket.Api.Tests/Extraction/ReceiptAmountIntegrityTests.cs`;
  - `ReceiptSpatialCalibrationTests.cs`;
  - `ReceiptTileMergeIntegrityTests.cs`.
- Test modificati:
  - AmountMatrix/* (quirk, scenari, Classify, invariante, H5D, P.IVA);
  - fuori dalla cartella Extraction, perché testa i miei file: `tests/bBasket.Api.Tests/ReceiptSpatialAssociationTests.cs`, dove `Spatial_v1_tolerances...` diventa `Spatial_v2_tolerances...` (Version spatial-v2, Detected 0,15).
- Golden rigenerati con BBASKET_REGEN_GOLDEN=1 dopo la verifica del diff. `prompt.txt` è byte-identico (nessun diff git). Diff di assemble.json:
  - tutti e 6: aggiunto `"SpatialRule": "spatial-v2"` (registrazione della versione della regola);
  - `table_desc_vat_price`, `table_with_quantity`, `two_tile_tall`: warning `UncitedTextOnAmountRow`. Motivo: l'intestazione non citata (L3 "DESCRIZIONE IVA PREZZO", "DESCRIZIONE QTA PREZZO IMPORTO", "ARTICOLO PREZZO") ha box Estimated contiguo alla prima riga articolo, quindi la riga è incerta → solo warning;
  - nessun cambio di AmountAssociation né di anomalie.
- Contratti: il checkpoint `AiReceiptExtraction` ha un campo JSON opzionale in più (`SpatialRule`), retrocompatibile; nessuna migrazione/API.

## Test ed evidenze
Build e test con `dotnet "C:\Program Files\dotnet\sdk\10.0.403\dotnet.dll" test tests\bBasket.Api.Tests\bBasket.Api.Tests.csproj -p:NoWarn=NU1507 -p:WarningsNotAsErrors=NU1507` (script di supporto nello scratchpad, fuori dal repo).

| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| Baseline mirata prima delle modifiche (AmountMatrix, NativeLayoutGolden, ReceiptSpatial, ReceiptEvidence, ReceiptTranscription, ReceiptReferenceAssembler, ReceiptExtraction, PricePublicationPolicy, ReceiptLayout, ReceiptSemantics) | .NET SDK 10.0.403, fake | 0 | 291 superati / 18 ignorati / 309 | log di sessione |
| Nuovi test sul codice NON corretto (red) | idem | 1 | 26 falliti / 19 superati / 45 | log di sessione |
| `--filter AmountMatrix` (finale) | idem, offline | 0 | 165 superati / 1 ignorato / 166 | amount-matrix.txt in bin |
| `--filter NativeLayoutGolden` (finale) | idem | 0 | 7 / 0 / 7 | |
| `--filter ReceiptAmountIntegrity\|ReceiptSpatialCalibration\|ReceiptTileMergeIntegrity` | idem | 0 | 46 / 0 / 46 | |
| Intero progetto senza DB (BBASKET_TEST_POSTGRES non impostata) | idem | 0 | 812 superati / 150 ignorati / 962 | |
| Intero progetto con DB (BBASKET_TEST_POSTGRES impostata solo nel processo; Postgres 18.7 usa e getta, db basket_test_r1) | idem | 1 | 958 superati / 3 falliti / 1 ignorato / 962 | vedi sotto |

I 3 fallimenti DB sono preesistenti sulla base 9db7e55: lo stesso trio compare nel log della base `dbtests-9db7e55.log` dello scratchpad del coordinatore (828/3/1). Sono:
- `PriceGatingTests.Unverified_line_stays_private_after_a_resave_and_is_published_only_after_the_owner_attests_it`: 412 base_revision_mismatch;
- `MarketPriceTests.Publishing_racing_a_revocation_never_leaves_an_active_observation_without_authorization`: invariante 0 vs 4;
- `ExtractionDiagnosticsDatabaseTests.Expired_artifacts_answer_404...`: OK invece di NotFound.

Toccano aree di EVR2 o market, non i miei file. ReceiptExtraction e ReceiptPublication DB sono verdi. Tutto offline/fake; nessuna chiamata live.

## Blocchi/rischi
1. Stacked residuo: un claim che cita due righe articolo complete consecutive, con l'importo sulla seconda, resta Stacked Verified se nessun altro claim cita la seconda riga. Il caso tipico (l'articolo della seconda riga citato dal suo evento) ora è declassato. Distinguere "riga di dettaglio" ("0,350 kg x 12,00 EUR/kg 4,20") da "altra descrizione" richiederebbe un'euristica sul testo, vietata dal brief.
2. M2 PARTIAL per scelta: un singolo importo Info prima del totale che non spiega lo scarto (punti, risparmio) resta informativo. Una riga articolo assorbita resta comunque visibile alla riconciliazione (NeedsReview), ed è segnalata quando il suo importo è pari allo scarto.
3. Nuove anomalie (`RowCitedByTwoEvents`, `UncitedTextOnAmountRow`, `EconomicRowAsInfo`): `ReceiptAnomalyReview` risolve solo UnreadAmount, quindi queste restano aperte e lasciano lo scontrino incomplete fino a una gestione dedicata. Da valutare con EVR2/coordinatore.
4. Il warning `UncitedTextOnAmountRow` appare sugli scontrini con intestazione di tabella e box Estimated contigui: è solo informativo, ma aumenta il rumore dei warning.
5. Nessun conflitto con EVR2: i file condivisi sono solo additivi in AiTypes/AiReceiptWireTypes.

## Ripresa
- Prossimo passo: review del diff nel worktree evR1, poi commit/integrazione da parte del coordinatore (non autorizzato a me).
- Opzionale: golden nativo attraverso il refiner. Estendere il record della fixture NativeLayoutGolden con una `Provenance` opzionale e un'immagine sintetica renderizzata con SkiaSharp (box Refined), registrando il golden con BBASKET_REGEN_GOLDEN=1.
- Non rifare: le sonde, la ricalibrazione e il diff golden sono già verificati.
- Checklist: diff reviewed (sì), tests recorded (sì), secrets excluded (la credenziale DB era solo nell'env di processo, nessuna stringa nel diff; P.IVA valida rimossa), handoff persisted (sì), coordinator notified (via SubagentHandback). TASKBOARD/LATEST non toccati.
