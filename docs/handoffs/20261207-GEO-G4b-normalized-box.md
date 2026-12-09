# Handoff GEO-G4b / box esatto sul normalizzato nelle evidenze / subagent geo-normalize

- Timestamp UTC: 2026-12-07T11:00Z
- Parent session ID / task packet path: coordinator session 7dffc30a (messaggio inline G4b; contratto C congelato in [GEO-UX-CONTRACTS](../execution/GEO-UX-CONTRACTS.md) §4.1)
- Handoff file destination and transfer to coordinator (source + canonical path): `docs/handoffs/20261207-GEO-G4b-normalized-box.md`, committato su `feature/geo-normalize-b` nel worktree `.claude/worktrees/agent-accd0b4860a666bb8`
- Active lock paths / claimed UTC: nessuno (ownership temporanea dei tipi di evidenza rilasciata con questo handoff)
- Autore/role (coordinator/subagent): subagent geo-normalize
- Requested / actual model ID and effort (Unknown if not exposed), profile, routing reason: requested not stated / actual claude-opus-5-5, effort Unknown
- Escalation (prior attempts, cause, next model) / delegation count: nessuna / 0
- Usage metrics if exposed: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD (or uncommitted diff): `feature/geo-normalize-b` dal `dev` locale 1ad665b; commit a61f049 (codice), 6ba70fd (test), più questo handoff. Nessun push, nessun merge.
- Assigned task, R IDs, gate, owner: GEO-G4b (aggiunta additiva al contratto C); owner geo-normalize. G5 non iniziato (attende il rilevatore G1 di geo-rows).
- Stato proposto: REVIEW
- Handoff precedenti consultati: [20261207-GEO-G4-normalize](20261207-GEO-G4-normalize.md)
- Spec/ADR e versione consultate: GEO-UX-CONTRACTS §4.1, ADR-37

## Scope e risultato
Obiettivo: oltre all'`originalBox` invariato (rettangolo racchiudente nello spazio del derivato), salvare ed esporre il box **esatto** letto sul normalizzato, perché con circa 2° di inclinazione il rettangolo racchiudente cresce di quasi un passo di riga. Non-scope: frontend e client generato (li rigenera il coordinatore), G5, migrazioni.

| Criterio | Esito | Prova |
|---|---|---|
| `normalizedBox` + `geometryVersion` nelle evidenze salvate e in `review.evidence[]`, solo per pagine trascritte sul normalizzato | PASS | `ReceiptNormalizationFlowTests.Tilted_photo…`: ogni evidenza con box ha `geometryVersion = geometry-v1` e `normalizedBox` uguale al box letto riportato sulla pagina |
| `originalBox` identico a prima | PASS | stessi asserti G4 sul checkpoint (rettangolo racchiudente nella fascia del derivato); suite completa verde, inclusi i golden nativi |
| Round trip: angoli di `normalizedBox` → `toDerivative` dentro `originalBox` | PASS | test unitario `Exact_normalized_box_maps_inside_its_enclosing_original_box` (contenuto e aderente entro 1e-5) e verifica end-to-end sulla vista `/extraction` |
| Assente quando la geometria non è Applied | PASS | `Page_that_cannot_be_normalized…`: nessun `normalizedBox`/`geometryVersion` nella vista, nessun `normalizedBbox` nel JSON del checkpoint |
| Ricevute e evidenze precedenti | PASS | campi nullable omessi quando null (`JsonIgnore WhenWritingNull`): JSON salvato di prima invariato, nessuna migrazione, nessun reprocessing |
| Isolamento invariato | PASS | un altro workspace riceve 404 su `/extraction`; `AuthorizationMatrixTests` verde |

## Modifiche
- `Ai/AiTypes.cs`: `AiEvidence` e `AiReceiptFragment` con `NormalizedBbox` e `GeometryVersion` opzionali (omessi nel checkpoint quando null).
- `Imaging/NormalizedSegmentMapper.cs`: `ToPage(box, normalizedSegment)` (frazioni del segmento → unità della pagina normalizzata, 6 decimali); `ToBand(extraction, …, geometryVersion)` compila `NormalizedBbox` e `GeometryVersion` su evidenze e frammenti mentre converte `Bbox`/`RawBbox` come prima.
- `Extraction/ReceiptExtractorStage.cs`: passa la versione della geometria della pagina.
- `Extraction/ReceiptExtractionTypes.cs`: `ReceiptFieldEvidence` con `NormalizedBox` e `GeometryVersion` opzionali, omessi quando null.
- `Extraction/ReceiptExtractionMapper.cs`: copia i due campi nell'evidenza salvata (anche per l'evidenza `rawText` dei frammenti); `geometryVersion` è valorizzato solo insieme a `normalizedBox`.

Forma JSON in `GET …/drafts/{draftId}/extraction`:
```
review.evidence[]: { fieldPath, fragmentId, pageIndex, segmentIndex, printedText, originalBox, readStatus, boxQuality,
  normalizedBox?: { x, y, width, height },   // unità [0,1] dell'immagine normalizzata della pagina (già orientata)
  geometryVersion?: "geometry-v1" }          // presenti insieme; assenti per pagine lette sul derivato e per dati precedenti
```
`normalizedBox` è nello spazio dell'immagine servita da `images[].normalized.href` (orientata, quindi senza `displayBox`); `originalBox` resta nello spazio dell'originale salvato. I campi sono omessi, non `null`, quando mancano.

## Test ed evidenze
| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| `dotnet test --filter NormalizedCoordinateTests` | .NET 10 | 0 | 13/13 | guardia di riflessione aggiornata ai box prodotti, round trip di contenimento |
| `dotnet test --filter ReceiptNormalizationFlowTests` | .NET 10, PostgreSQL 18 locale, fixture extractor | 0 | 2/2 | vista `/extraction` su pagina Applied e non Applied, isolamento |
| `dotnet test src/backend/bBasket.sln` | idem | 0 | 1275/1275, 157 s | log locale fuori repo |

Test omessi: nessuno nel perimetro; nessun live smoke, niente UI (fuori ownership).

## Blocchi/rischi
- Export OpenAPI e client generato da rigenerare (coordinatore): due nuove proprietà opzionali su `ReceiptFieldEvidence`.
- Il box esatto è quello dichiarato dal trascrittore (dopo il raffinamento) sul normalizzato: la sua precisione è quella del trascrittore, non della geometria.
- Gli asserti sono su foto sintetiche con origine EXIF 1; la catena con le 8 origini è coperta dai test G4 su `originalBox`, mentre `normalizedBox` non dipende dall'origine.

## Ripresa
Review e merge in `dev` locale da parte del coordinatore, poi rigenerazione di OpenAPI e client e uso nella UI (vista predefinita normalizzata, §4.1). G5 resta in attesa del messaggio del coordinatore dopo G1. Non rifare: nulla. Checklist: diff riesaminato, test registrati, nessun segreto o dato reale, handoff committato.
