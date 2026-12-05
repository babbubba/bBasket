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

## Round 2 (seconda review economica, APPROVE WITH CHANGES)

- Base: `fix/ev-review-core` fast-forward a c82ea5b (merge EVR1+EVR2, `AiHarness.MaxPromptBytes`). Diff NON committato.
- Input: `docs/handoffs/20261204-EV-rereview-economic.md` e le sonde `ZzReviewProbes`/`ZzReviewTileProbes` dello scratchpad.
  - Le sonde sono state copiate solo temporaneamente per l'esecuzione e poi rimosse; non sono nel diff.
  - Sul codice c82ea5b: 12 sonde fallite su 16.
- Test permanenti scritti prima delle correzioni:
  - nuovo file `tests/bBasket.Api.Tests/Extraction/ReceiptAmountIntegrityRound2Tests.cs`;
  - 3 test aggiunti in `ReceiptTileMergeIntegrityTests.cs`.
  - Esecuzione red: exit 1, 10 falliti / 16 superati / 26. I superati sono i positivi che proteggono dai falsi positivi più i test di round 1.

| Finding | Stato | Correzione / prova |
|---|---|---|
| MJ1 own-row tramite box secondario | FIXED | `ReceiptSpatialRules.Assess`: la scorciatoia OnOwnRow vale solo se l'ancora (la prima riga propria posizionata, cioè la descrizione) è sulla riga del token, altrimenti si applica il ramo stacked. Nella sonda il testo estraneo sulla riga dà Unverified e l'anomalia `UncitedTextOnAmountRow`. Test: `An_amount_reached_through_a_secondary_box...`; positivo: box PROMO sulla riga della propria descrizione → Verified |
| MJ2 riga aggiunta da Widen | FIXED | Nuovo flag `Claim.WidenedAmount`. Vale per un importo preso da una riga aggiunta da `Widen` solo per ordine di stampa (non NominalSameRow con le righe citate), con testo proprio (`HasOwnText`) e che non fornisce anche quantità e prezzo unitario coerenti: la riga resta al massimo Unverified. Test: `A_widened_row_with_its_own_description...`; positivo: riga di dettaglio "2 x 0,60 1,20" che fornisce qty+prezzo unitario → Verified |
| mn2 suffisso IVA | FIXED | Con `own.Count == 0` il controllo di occupazione vale sempre. Una riga di un altro claim sulla riga del token → Conflict AmountOnForeignRow. Un testo non citato → Unverified, fuori dalla propria riga, con anomalia `UncitedTextOnAmountRow`. Una riga intera citata da sola con la riga libera resta Verified. Test: `A_price_box_with_a_vat_letter_on_another_claims_row...`, `...beside_an_uncited_description...`, positivo `A_full_row_cited_alone...` |
| mn3 Note sulla riga di un importo impilato | FIXED | `StackedAmountBeside`: una Note sicuramente sulla riga di un importo accettato non OnOwnRow dà l'anomalia `UncoveredAmount/EconomicRowAsNote` (D5) e non viene allegata. Test: `A_description_read_as_a_note_on_the_row_of_a_stacked_amount...`; positivo: Note su una riga propria sotto l'articolo → annotazione |
| mn4 sottoinsiemi Info | FIXED (semplice) | Ricerca esaustiva limitata a `MaxInformationalSubset` = 12 importi (al massimo 4096 sottoinsiemi; oltre, tutti segnalati, fail-closed). Si segnalano i membri di ogni sottoinsieme di almeno 2 importi a somma zero e di ogni sottoinsieme non vuoto pari allo scarto non nullo totale − (righe + rettifiche). Sostituisce le regole coppia/somma/singolo. Test: tre omaggi più punti (0,50 / 1,00 / 1,50- segnalati, 12,00 no); sottoinsieme 1,00+0,70 = scarto |
| mn5 ResolveGroups | FIXED | Confronto per multiinsieme di parole: stesse parole in ordine diverso → nessun conflitto. Regola Fuller: un lato le cui parole contengono strettamente quelle dell'altro sopravvive senza conflitto (FusedFuller), come per le coppie. Test: box lettera IVA in più → Verified, nessun conflitto; ordine diverso → Verified; parola diversa → ancora TileReadDisagreement |
| mn6 testo senza posizione | FIXED | `NearInPrint` in `Check`: uno stranger senza box conta solo se è stampato tra il token e una riga propria, o se nessuna riga posizionata lo separa dal token nell'ordine di stampa. Test: intestazione senza box → stacked Verified; testo senza box tra descrizione e importo → ancora non Verified |
| mn1 | NON CHIUSO (rischio accettato, ADR-36) | La regola di MJ2 non lo chiude: nella sonda R1 il claim cita esplicitamente entrambe le righe articolo, senza Widen. Neanche MJ1: l'ancora è sopra e il ramo stacked verifica, perché la seconda descrizione è una riga propria. È strutturalmente identico a un articolo con riga di dettaglio citata ("2 x 0,60" accanto all'importo, sonda R6, che deve restare Verified): distinguerli richiede il contenuto del testo. Applicare la regola MJ2 a tutte le righe proprie non-ancora con testo declasserebbe tutti i dettagli citati che non forniscono qty+prezzo unitario (es. "0,350 kg x 12,00 EUR/kg 4,20" quando il modello non nomina quei token, multi_line_item, NAT) e i box secondari con testo. Il comportamento attuale è fissato dal test `Accepted_risk_a_claim_citing_two_complete_article_rows...` |
| mn7 | nessuna modifica | come richiesto (sonde R7/R8 ancora rosse per scelta: il ledger intercetta `PaymentMismatch`) |

Sonde del revisore dopo le correzioni: 13 su 16 superate. Restano rosse solo R1 (mn1, rischio accettato) e R7/R8 (mn7).

Modifiche di round 2:
- `ReceiptSpatialRules.cs`: `Assess`, con ancora e occupazione per own vuoto; doc aggiornata.
- `ReceiptReferenceAssembler.cs`:
  - `WidenedAmount` e `widenedApart`;
  - `NearInPrint`, `StackedAmountBeside`;
  - sottoinsiemi Info e `MaxInformationalSubset`.
- `ReceiptExtractionTiles.cs`: `ResolveGroups` con multiinsieme di parole e Fuller, `Contains`.
- Nessun tipo condiviso modificato.
- Golden: nessuna modifica (`NativeLayoutGolden` verde senza rigenerazione); `prompt.txt` byte-identico.

Casi nativi (invariati):
- CRACKER (riga singola full-text) Verified;
- FORMAGGIO e SALUME (multiriga Estimated) Unverified;
- righe singole degli altri golden Verified;
- calibrazione: multiriga Refined Verified, Estimated Unverified, prezzo separato con rumore del 10% Verified.

| Comando | Exit | Esito |
|---|---|---|
| Round-2 red (`ReceiptAmountIntegrityRound2` + `ReceiptTileMergeIntegrity`) su c82ea5b | 1 | 10 falliti / 16 superati / 26 |
| Suite Extraction/PriceGating/PricePublication/ReceiptAnomaly/ReceiptSpatial/ReceiptReferenceAssembler (dopo) | 0 | 373 / 30 ignorati / 403 |
| `--filter AmountMatrix` | 0 | 165 / 1 ignorato / 166, nessun problema silenzioso |
| `--filter NativeLayoutGolden` | 0 | 7 / 0 / 7 |
| Progetto intero senza DB | 0 | 835 superati / 153 ignorati / 988 |
| Progetto intero con DB (BBASKET_TEST_POSTGRES solo nel processo, basket_test_r1) | 0 | 987 superati / 0 falliti / 1 ignorato / 988 |

Rischi round 2:
- **Effetti di MJ1:** un claim che cita prima una riga sopra la descrizione (es. etichetta promozionale stampata sopra) non è più OnOwnRow ma stacked. Resta Verified se nulla di estraneo è nel mezzo; però può essere declassato da un incrocio e il testo non citato sulla sua riga dà anomalia invece di warning.
- **Effetti di mn4:** con più importi Info la ricerca per sottoinsiemi può segnalare coincidenze (punti fedeltà che per caso eguagliano lo scarto): sono falsi positivi verso la revisione, mai verso il mercato.
- **Ownership:** rilasciata.

## Round 3 (falso positivo dal replay live: totale con etichetta e importo in box separati)

- Base: fast-forward di `fix/ev-review-core` a ad7f46b (`fix/receipt-evidence-amounts`). Diff NON committato.
- Il caso è riprodotto solo con dati sintetici (12,34 = 7,34 + 5,00; nessun valore del replay).
- Causa: Total citato con il solo box dell'importo, con l'etichetta non citata sulla stessa riga visiva. La regola mn2 di round 2 (own vuoto, riga di soli importi, riga occupata da un testo non citato) dava Conflict/AmountOnForeignRow, quindi il totale veniva scartato → MissingFact:Total → ledger MissingTotal.

Correzione (solo struttura, nessuna euristica sul testo):
- `ReceiptReferenceAssembler.AdoptableLabel`:
  - Si applica a un totale o a un pagamento (anche tender/change: `!claim.Economic`) citato dal solo frammento dell'importo, con una riga di soli importi e posizionata.
  - Il frammento viene adottato come etichetta (`Claim.Label`) quando valgono tutte queste condizioni:
    - nessuna riga di un altro claim può stare sulla riga (`SameRow != false`);
    - esattamente un testo, non citato da nulla nella risposta, è sicuramente sulla riga (`SameRow == true`);
    - nessun altro testo ha posizione incerta;
    - quel testo non stampa importi.
  - Effetto: l'etichetta diventa una riga propria (`RefsOf`), quindi la regola dell'ancora dà Verified sulla propria riga. Il frammento è marcato covered (nessuna anomalia UncitedRow) e si aggiunge il warning `LabelFromVisualRow`.
- `ReceiptSpatialRules.Assess`, nuovo parametro `document`: per un totale o un pagamento un testo non citato sulla riga dà Unverified, mai Conflict. La riga di un altro claim resta Conflict.
- L'elenco degli importi accettati per il controllo del testo non citato ora include anche totale e pagamenti, così con due testi sulla riga (o posizione incerta) il totale resta Unverified e la riga viene riportata.
- I claim di acquisto e rettifica mantengono il comportamento di round 2 (Conflict).
- Tipo condiviso, solo additivo: `ReceiptExtractionWarnings.LabelFromVisualRow`.

Test (`tests/bBasket.Api.Tests/Extraction/ReceiptAmountIntegrityRound3Tests.cs`).

Red sul codice ad7f46b: exit 1, 3 falliti / 4 superati / 7. I test Estimated e quelli di regressione erano già verdi e fanno da protezione.

| Caso | Atteso, ora verificato |
|---|---|
| Box Refined, Total citato con il solo importo | totale 12.34 tenuto, nessun AmountAssociationUnverified, warning LabelFromVisualRow, nessuna anomalia, ledger Reconciled |
| Pagamento (carta) citato con il solo importo | pagamento tenuto, LabelFromVisualRow, nessun Conflict |
| Due testi non citati sulla riga | totale tenuto Unverified, entrambe le righe riportate (UncitedTextOnAmountRow), nessun Conflict |
| Etichetta sulla riga citata da un altro claim | Conflict AmountOnForeignRow, totale scartato |
| Item di soli importi con descrizione non citata sulla riga (regressione mn2) | Conflict invariato |
| Box Estimated, 1 o 2 testi | totale tenuto Unverified, mai scartato, nessuna adozione |

Golden: nessuna modifica (`NativeLayoutGolden` verde senza rigenerazione); `prompt.txt` byte-identico.

| Comando | Exit | Esito |
|---|---|---|
| Suite Extraction/PriceGating/PricePublication/ReceiptAnomaly/ReceiptSpatial/ReceiptReferenceAssembler | 0 | 380 / 30 ignorati / 410 |
| `--filter AmountMatrix` | 0 | 165 / 1 ignorato / 166 |
| `--filter NativeLayoutGolden` | 0 | 7 / 0 / 7 |
| Progetto intero senza DB | 0 | 842 superati / 153 ignorati / 995 |
| Progetto intero con DB (BBASKET_TEST_POSTGRES solo nel processo) | 1 | NON VALIDO: 220 falliti / 774 / 1 ignorato. Tutti i fallimenti sono `SocketException` (connessione rifiutata): il Postgres usa e getta riservato non era in esecuzione (`Test-NetConnection` False, nessun container sulla sua porta). Non ho usato altri database |

Rischi round 3:
- **Etichetta adottata sbagliata:** un testo non citato che non è l'etichetta (ma è l'unico sulla riga, con box sicuri) viene adottato. Il totale resta comunque quello stampato e il ledger lo verifica.
- **Rumore dei warning:** includere totale e pagamenti nel controllo del testo non citato può aggiungere warning `UncitedTextOnAmountRow` sulle righe del footer con posizione incerta. Nessun cambio nei golden né nella matrice.
- **Da rifare:** la suite DB, quando il Postgres riservato è di nuovo attivo. (Fatto dal coordinatore su 70efd25: 994/0.)

## Round 4 (review di 70efd25: m1, m2)

Base `70efd25`, nessun commit. File toccati: `ReceiptReferenceAssembler.cs`, nuovo `tests/bBasket.Api.Tests/Extraction/ReceiptAmountIntegrityRound4Tests.cs`. `prompt.txt` e golden `assemble.json` invariati (nessun diff).

**Red first:** 8 test nuovi, 6 rossi prima della correzione (i 5 equivalenti di P1, P2, P3, P4 e lettura del metodo dall'etichetta, più il caso reale "totale e tender in fondo citati solo dall'importo", che m1 rompeva). I due controlli (etichette citate, riga estranea incerta) erano già verdi. Valori sintetici diversi da quelli delle sonde per P1/P2. Le sonde del reviewer `ZzReviewProbes3` copiate in via temporanea: 6/6 verdi, poi rimosse.

**m1, correzione:** l'adozione dell'etichetta non avviene più dopo il loop. Ora un pre-pass (`AdoptLabels`) gira prima dei loop dei fatti e degli eventi e lavora sulla risposta. L'etichetta adottata entra nei refs citati del fatto o dell'evento (`WithLabel`, in ordine di stampa) e in `citedByAnswer`. Così `LabelOf` (`IsChange`, regola "tender etichettato voucher/carta è un pagamento applicato", metodo dal label), il controllo spaziale (regola dell'àncora), i `FragmentIds` del wire e la copertura la vedono senza casi speciali. Ho rimosso `Claim.Label`, `RefsOf` e la vecchia `AdoptableLabel(Claim)`. Se l'evento viene poi scartato (es. `DuplicateEvent`), l'anomalia nomina anche l'etichetta adottata.

**m2, correzione (solo struttura e ordine di stampa, nessun testo):** si adotta un'etichetta solo se:
- l'importo è stampato dopo ogni riga di acquisto citata dalla risposta;
- per un pagamento, tender o resto: dopo le righe del totale (se la risposta lo cita). Blocca P3;
- per il totale: nessun frammento non citato che stampa denaro tra l'importo e la prima riga di pagamento successiva (o la fine). Blocca P4: lì la vera riga del totale non è citata.
Restano le condizioni del round 3: un solo testo non citato sicuramente sulla riga, nessun importo in quel testo, nessuna riga di altri fatti o eventi e nessuna posizione incerta. Altrimenti l'importo resta Unverified (regola `document`) e la riga del testo non citato è segnalata (`UncitedRow/UncitedTextOnAmountRow`), come nel caso dei due testi.

| Test (Round4Tests) | Atteso |
|---|---|
| Tender e resto citati solo dall'importo | un pagamento Cash 12,34 (dato 20,00, resto 7,66), etichette nei FragmentIds, nessuna anomalia |
| Tender e resto con etichette citate (controllo) | Cash 12,34, nessuna adozione |
| Tender voucher citato solo dall'importo + tender contanti | Voucher 8,00 + Cash 22,00, `TenderReadAsPayment`, nessun `DuplicateEvent` |
| Pagamento citato solo dall'importo, metodo Unknown | metodo Card letto dall'etichetta adottata (`PaymentMethodFromLabel`) |
| Box importo di un articolo citato come pagamento | nessuna adozione, anomalia sulla descrizione, Unverified, incompleto |
| Box importo di un articolo citato come totale | nessuna adozione, anomalia sulla descrizione, incompleto |
| Totale e tender in fondo citati solo dall'importo (caso reale) | etichette adottate, Verified, Cash = totale, nessuna anomalia |
| Testo di un altro claim in posizione incerta sulla riga del totale | nessuna adozione, totale mantenuto |

| Comando | Exit | Esito |
|---|---|---|
| `--filter ReceiptAmountIntegrityRound` (round 2/3/4) | 0 | 29 / 0 / 29 |
| `--filter AmountMatrix\|NativeLayoutGolden` | 0 | 172 / 1 ignorato / 173 (golden invariati) |
| Progetto intero senza DB | 0 | 850 superati / 153 ignorati / 1003 |
| Progetto intero con DB (BBASKET_TEST_POSTGRES solo nel processo, database riservato) | 0 | 1002 superati / 1 ignorato / 1003 |

Rischi round 4:
- **Pagamento stampato prima del totale:** un layout che stampa un pagamento sopra il totale non adotta più l'etichetta. Esito sicuro: importo Unverified con la riga segnalata, mai perso.
- **Importi non citati dopo il totale** (es. IVA non citata prima dei pagamenti, o fino alla fine se non ci sono pagamenti) bloccano l'adozione del totale. Stesso esito sicuro, solo più revisione. Quelle righe sono comunque già anomalie di copertura.
- **Residuo P3 senza totale citato:** se la risposta non cita il totale, un box importo di articolo citato come pagamento dopo l'ultima riga di acquisto citata può ancora adottare la descrizione. In quel caso la riga del totale vera resta non citata: se il suo importo non è già regolato, finisce in `UncoveredPrintedAmount`.

## Round 5 (regressione del replay reale dopo il round 4)

Base `ddc399b` (fast-forward da 39759bd), nessun commit. File toccati: `ReceiptReferenceAssembler.cs`, nuovo `tests/bBasket.Api.Tests/Extraction/ReceiptAmountIntegrityRound5Tests.cs`. `prompt.txt` e golden `assemble.json` invariati.

**Causa:** la regola P4 del round 4 ("nessun importo non citato tra il totale e la prima riga di pagamento") bloccava il footer reale. Lì, tra il totale e il buono, c'è una riga riepilogo del pagamento elettronico che l'interprete non cita.

**Criterio (struttura e importi citati, nessun testo):** un importo non citato in quella finestra non blocca l'adozione se la risposta conferma il totale due volte:
- il totale è uguale alla somma delle righe di acquisto e delle rettifiche citate (token monetari citati; nessuna conferma se un evento non ha importo leggibile o se c'è un evento Unknown);
- se la risposta cita pagamenti, è uguale anche a quanto pagano (applicati + tender − resto; nessuna conferma se ne manca uno).

Restano tutte le altre condizioni (ordine di stampa, un solo testo sicuro sulla riga, nessuna riga altrui). Serve solo a decidere se adottare l'etichetta: nessuna riga e nessun pagamento viene accettato o promosso. Ho aggiunto la seconda conferma (i pagamenti) perché con le sole righe una variante di P4 adotterebbe in silenzio: un articolo 5,00, il box 5,00 del secondo articolo citato come totale, la vera riga del totale 10,00 non citata e un pagamento 10,00. Il doppio conteggio della sezione dettaglio non porta all'adozione: l'esito è prudente, totale Unverified con l'etichetta segnalata.

| Test (Round5Tests) | Rosso prima | Atteso |
|---|---|---|
| Struttura reale: totale citato solo dall'importo, IVA (Info) citata solo dall'importo, riepilogo elettronico non citato, buono citato, sezione dettaglio con carta citata | sì | totale adottato, Verified, `LabelFromVisualRow`, pagamenti 8,00 + 4,34, nessuna anomalia, ledger Reconciled |
| Stesso footer, pagamenti che non pagano il totale | no (guardia) | nessuna adozione, etichetta del totale segnalata |
| Box di un articolo come totale, uguale all'altra riga citata, pagamento = vero totale | no (guardia) | nessuna adozione, descrizione segnalata, incompleto |

Le sonde `ZzReviewProbes3` (P1–P5) sono state copiate in via temporanea: 6/6 verdi, poi rimosse.

| Comando | Exit | Esito |
|---|---|---|
| test di integrità round 2–5 + AmountMatrix + NativeLayoutGolden | 0 | 204 superati / 1 ignorato / 205 (golden invariati) |
| Progetto intero senza DB | 0 | 853 superati / 153 ignorati / 1006 |
| Progetto intero con DB (BBASKET_TEST_POSTGRES solo nel processo, database riservato) | 0 | 1005 superati / 1 ignorato / 1006 |

Rischi round 5:
- **Coincidenza di importi:** un box importo errato, citato come totale, viene adottato solo se è uguale sia alle righe sia ai pagamenti citati. In quel caso il ledger torna comunque con gli importi stampati.
- **Riepilogo non citato:** resta senza anomalia quando il suo importo è già regolato da un pagamento. È lo stesso comportamento di prima del round 4.
