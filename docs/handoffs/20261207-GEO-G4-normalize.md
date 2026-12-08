# Handoff GEO-G4 / preprocessing fase A (geometria della pagina) / subagent geo-normalize

- Timestamp UTC: 2026-12-07T09:30Z
- Parent session ID / task packet path: coordinator session 7dffc30a (task packet inline: GEO-G4, contratti [GEO-UX-CONTRACTS](../execution/GEO-UX-CONTRACTS.md) §2/§4/§5/§6)
- Handoff file destination and transfer to coordinator (source + canonical path): `docs/handoffs/20261207-GEO-G4-normalize.md`, committato su `feature/geo-normalize` nel worktree `.claude/worktrees/agent-accd0b4860a666bb8`
- Active lock paths / claimed UTC: nessuno (ownership G4 rilasciata con questo handoff)
- Autore/role (coordinator/subagent): subagent geo-normalize (worker-complex)
- Requested / actual model ID and effort (Unknown if not exposed), profile, routing reason: requested not stated / actual claude-opus-5-5, effort Unknown; sviluppo con analisi geometrica e contratto API
- Escalation (prior attempts, cause, next model) / delegation count: nessuna / 0 (una compattazione del contesto durante la sessione)
- Usage metrics if exposed: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD (or uncommitted diff): `feature/geo-normalize` da `dev` bcaa78d; end HEAD = commit di questo handoff (vedi `git log bcaa78d..feature/geo-normalize`). Nessun push, nessun merge, `dev` non toccato.
- Assigned task, R IDs, gate, owner: GEO-G4 = preprocessing fase A (GEO-UX-PLAN §5, §6, §12); owner geo-normalize; G5 non iniziato
- Stato proposto: REVIEW (criteri verificati, serve review indipendente di sicurezza e architettura prima del merge in `dev`)
- Handoff precedenti consultati: [20261207-GEO-B-preprocessing-tech](20261207-GEO-B-preprocessing-tech.md)
- Spec/ADR e versione consultate: AGENTS.md (baseline 3.4), GEO-UX-CONTRACTS (§2 contratto A, §4 contratto C, §5 versioni, §6 ownership), GEO-UX-PLAN §5/§6/§12, docs/spec/09, ADR-36, formato ADR di DECISIONS.md

## Scope e risultato
Obiettivo: normalizzazione geometrica deterministica della pagina prima del tiling (bordi, ritaglio conservativo, inclinazione e prospettiva), con derivato normalizzato separato, catena delle coordinate e contratto C dell'API. Non-scope: rilevamento delle righe (contratto A, geo-rows), legami e tipi di evidenza (geo-links), frontend e client generato (review-ux/coordinatore), G5, chiamate AI, deploy.

Fatto:
- ADR-37 (OpenCvSharp4 4.13 slim, regole di isolamento, limiti, arm64, politica di scala, spazio delle coordinate, rollback) e riga in docs/spec/09.
- `IReceiptGeometryAnalyzer` / `OpenCvReceiptGeometryAnalyzer` (`geometry-v1`), `Homography`, `PageGeometry` (stato, motivo, matrici 3×3 e inversa, dimensioni, ritaglio, metriche, slot versione rilevatore righe).
- Persistenza: tabella additiva `personal.receipt_page_geometries` (migrazione `GeoPageGeometry`), derivato normalizzato come nuovo oggetto solo se Applied, sweep che lo considera referenziato, `Imaging:Normalization:Enabled` (default true).
- Un solo aggancio in `ReceiptExtractorStage` prima del tiling; evidenze riportate nello spazio del derivato prima del salvataggio (`NormalizedSegmentMapper`).
- Contratto C: `images[].normalized` su bozza e revisione, endpoint autorizzato `GET /api/v1/receipt-images/{id}/normalized`.

### Criteri di accettazione (GEO-UX-PLAN §12, preprocessing)
| Criterio | Esito | Prova |
|---|---|---|
| Originale e derivato corrente invariati (hash) | PASS | `ReceiptNormalizationFlowTests.Tilted_photo…`: sha256 dei file di originale e derivato = valori registrati e upload, anche dopo lo sweep; l'endpoint dell'originale restituisce i byte caricati |
| Derivato normalizzato salvato solo se Applied | PASS | stesso test (oggetto nuovo, hash verificato, chiave diversa); `Page_that_cannot_be_normalized…`: riga non Applied senza oggetto; check DB `ck_receipt_page_geometry_applied` (test di migrazione) |
| Fallback con motivo | PASS | `edge_missing` (bordo fuori inquadratura), `paper_coverage` (sfondo bianco), `landscape_paper` (90°), `not_needed` (scontrino dritto), `image_too_small/large`; errori di storage, decodifica o nativi → derivato corrente senza salvare nulla |
| Round trip delle coordinate < 0,5 px | PASS | analizzatore < 1e-12 px su tutto il fotogramma; catena originale → orientato → derivato → normalizzato → box salvato → `ToOriginal` per tutte le 8 origini EXIF < 0,5 px dell'originale (`NormalizedCoordinateTests`) |
| Nessun ritaglio dentro la carta | PASS | sintetici: carta che tocca il bordo (nessun taglio verticale, solo cuneo bianco ≤2% sopra/sotto), carta dentro l'inquadratura (ritaglio su 4 lati fuori dalla carta, margini ≥1,5% asseriti), sfondo bianco, bordo mancante e 90° in fallback; campioni reali L e T Applied con bordi della carta interni all'uscita e verifica visiva |
| Residuo centrale ≤ 1° | PASS | sintetico 0,007° (righe vere); reali L 0,5°, T 0,8° (dispersione 7,9→2,0 e 8,5→2,4) |
| ≤ 300 ms per pagina, thread fissi | PASS | 1 thread, 1080×1920, analisi + JPEG: sintetico mediana 136 ms (suite completa, collezione seriale); reali mediana 97 ms (L) e 135 ms (T); nell'immagine Docker (Release) 85 ms |
| Memoria rilasciata | PASS | 40 analisi: working set −6,4 MB; picco di processo 110–117 MB |
| Margine ≥2%, solo orizzontale se la carta tocca il bordo, niente upscale | PASS con interpretazione | margine = max(4 px, 2% della larghezza della carta); scala 1 al centro, scala locale [0,7; 1,35], pixel di uscita ≤ derivato (ADR-37 §5, deviazione dichiarata dal «mai upscale» letterale) |
| Nessun warp non liscio, contrasto o binarizzazione dell'uscita | PASS | un'unica omografia, `WarpPerspective` lineare, bordo bianco costante |
| Un solo aggancio prima del tiling; coordinateSpace + geometryVersion per segmento | PASS con scelta | aggancio unico in `ReceiptExtractorStage`; segmenti ed evidenze salvati nello spazio del derivato (fascia), `coordinateSpace` non emesso (= Derivative); versione sulla riga di geometria e in `images[].normalized.geometryVersion` |
| Endpoint autorizzato con test di isolamento | PASS | proprietario 200 `image/jpeg` + `nosniff` con i byte salvati; altro workspace 404; switch spento 404; `AuthorizationMatrixTests` (rotta nuova classificata automaticamente) PASS |
| Rollback `Imaging:Normalization:Enabled=false` | PASS | host con opzione spenta: vista senza `normalized`, endpoint 404 |
| Build Docker con runtime nativo e analizzatore nell'immagine | PASS | `docker build` exit 0; smoke nell'immagine (`--network none`, root read-only) con DLL e `.so` dell'immagine: Applied 475×1917, centro 0°; `ldd` solo libc/libstdc++/libm/libgcc; `deps.json` risolve la `.so` |

## Modifiche
| Commit | Contenuto |
|---|---|
| 1792a42 | `Directory.Packages.props`, csproj Infrastructure, 4 lock file (OpenCvSharp4 + runtime slim, transitiva System.Memory 4.6.3); ADR-37 in `docs/adr/DECISIONS.md`; riga in `docs/spec/09` |
| ff3bc33 | `Infrastructure/Imaging/*` (Homography, PageGeometry e opzioni, analizzatore `geometry-v1`, record e modello EF, `ReceiptPageNormalizer`, `NormalizedSegmentMapper`); `BasketDbContext`; migrazione additiva `20261207063741_GeoPageGeometry` + snapshot; `StorageMaintenance` (oggetto normalizzato referenziato) |
| b37780b | `Extraction/ReceiptExtractorStage.cs`: aggancio unico prima del tiling, budget sui segmenti normalizzati, checkpoint e osservazioni nello spazio del derivato, registrazione `AddReceiptNormalization` |
| b719fb1 | API: `Receipts/ReceiptNormalizedImages.cs` (nuovo), `ReceiptImageView.Normalized`, bozza (`ReceiptWorkflow`) e revisione (`ReceiptHistory`), endpoint `GET /receipt-images/{id}/normalized` |
| d3a7a73 | analizzatore: al massimo 20 000 pixel d'inchiostro per fascia nella ricerca dell'angolo (tempo circa dimezzato, risultati reali invariati); ADR-37 §3 aggiornato |
| 49c8777 | test `tests/bBasket.Api.Tests/Imaging/*` (analizzatore sintetico, catena coordinate, migrazione, flusso end-to-end) e adeguamento di `AttestationAuditMigrationTests` alla nuova migrazione |

Schema: tabella `personal.receipt_page_geometries` (workspace-owned, filtro globale; unique (workspace, derived_sha256, geometry_version) e (workspace, normalized_key) filtrato; check su stato, coerenza Applied e dimensioni). Configurazione nuova: `Imaging:Normalization:Enabled` (default true), `Threads` (1, range 1–4), `MaxPixels` (6 000 000). Nessun cambio di prompt, contratti AI, modelli o configurazione AI.

Contratto C (forma finale proposta per il freeze del coordinatore):
```
images[]: { id, pageIndex, mimeType, bytes, href,
  normalized?: { href: "/api/v1/receipt-images/{id}/normalized", geometryVersion: "geometry-v1",
                 toDerivative: number[9], fromDerivative: number[9], width: int, height: int } }
```
- `normalized` presente solo se la geometria della pagina è Applied con la versione corrente e la normalizzazione è abilitata (assente o null altrimenti).
- Matrici 3×3 row-major in coordinate unitarie: `toDerivative` porta (u, v) ∈ [0,1]² dell'immagine normalizzata in [0,1]² del derivato corrente (= originale come mostrato, con orientamento EXIF applicato); `fromDerivative` è l'inversa. Uso: (x, y, w) = M·(u, v, 1), punto = (x/w, y/w).
- `segments[].geometry.coordinateSpace/geometryVersion`: **non emessi**. Tutte le evidenze persistite (`originalBox`, segmenti) restano nello spazio del derivato/originale come prima di G4 (assente = Derivative). Non esiste quindi un box in spazio normalizzato che la UI possa disegnare per errore sull'originale.
- Regola per la UI: sull'immagine normalizzata le evidenze si disegnano solo trasformando i quattro angoli del box (frazioni del derivato) con `fromDerivative` (quadrilatero, non rettangolo). Proposta prudente: originale come vista predefinita, normalizzata come toggle.

Consumer da aggiornare (non toccati, ownership altrui): export `src/frontend/openapi/api-v1.json` e client generato (`ReceiptImageView.normalized`, nuovo endpoint), toggle UI (review-ux).

## Test ed evidenze
| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| `dotnet test src/backend/bBasket.sln` (suite completa, `BBASKET_TEST_POSTGRES` sul container `bbasket-test-pg`) | .NET 10, PostgreSQL 18 locale, fake provider | 0 | 1251/1251 superati, 124 s | log locale fuori repo |
| `dotnet test --filter ReceiptGeometryAnalyzerTests` con `BBASKET_GEOMETRY_SAMPLES` (2 originali privati, solo metriche) | idem | 0 | Applied entrambi | L 448×1989, centro 0,5°, scala 0,91–1,26; T 654×2000, centro 0,8°, scala 0,91–1,23 |
| `dotnet test --filter MigrationTests` | idem | 0 | 8/8 | `GeoPageGeometryMigrationTests` e test di migrazione esistenti |
| `dotnet ef migrations has-pending-model-changes` | dotnet-ef 10.0.15 | 0 | nessuna modifica pendente | — |
| `docker build -t bbasket-api:g4 .` e baseline da `git archive bcaa78d` | Docker overlayfs | 0 / 0 | immagini OK | layer `COPY /app/publish` 531 → 594 MB (+63 MB: `.so` 61 MB + `OpenCvSharp.dll` 1 MB); `.Size` riportato 1042 → 1131 MB; `.so` gzip 25,4 MB |
| smoke dell'analizzatore nell'immagine (`--network none --read-only`, DLL e `.so` dell'immagine, foto sintetica) | container `bbasket-api:g4` | 0 | Applied | mediana 85 ms, picco 110 MB, x64 |

Test omessi: nessun live smoke (niente AI, niente deploy per mandato); nessun test UI (frontend fuori ownership). Il test sulle foto reali è opt-in e stampa solo numeri; nessuna immagine reale o output nel repo. Una prima esecuzione della suite completa ha fallito 2 test (lista migrazioni attesa in `AttestationAuditMigrationTests`; misure di tempo e memoria contaminate dai test paralleli): corretti con l'adeguamento della lista e la collezione seriale `ImagingPerformance`, poi suite verde.

## Blocchi/rischi
- **Deviazione dichiarata da «mai upscale»** (ADR-37 §5): scala 1 al centro, estremità lontana ingrandita fino a 1,26 sui campioni reali. Il coordinatore conferma o chiede la regola rigida, che riduceva un campione al 74%.
- **Margine sui campioni reali**: residuo centrale T 0,8° con soglia 1°; con il fit ai minimi quadrati L era 1,2° (Rejected), il fit minimax lo porta a 0,5°. Due soli campioni reali: serve un set più ampio prima di considerare `geometry-v1` stabile.
- **Rettangoli racchiudenti**: i box letti sul normalizzato e riportati nel derivato sono un po' più grandi (rotazione di pochi gradi). Le regole spaziali girano già sul normalizzato, quindi la verifica non ne risente; la UI vede box leggermente più larghi. Box esatti richiedono il follow-up sotto.
- **OpenAPI e client non rigenerati**: `src/frontend/openapi/api-v1.json` e il client generato appartengono a review-ux/coordinatore; il campo `normalized` e il nuovo endpoint vanno esportati e rigenerati prima della UI.
- **Cancellazione futura delle immagini**: oggi non esiste; quando esisterà, la riga di geometria (chiave per hash del derivato) e il suo oggetto vanno rimossi se nessun'altra immagine del workspace ha lo stesso derivato.
- **Concorrenza**: un lock di processo serializza le analisi native (circa 100–250 ms ciascuna); con molte pagine in parallelo le estrazioni si accodano su quel lock. Accettabile con il container singolo attuale.
- **arm64**: nessun runtime slim per OpenCvSharp4; su arm64 `Imaging:Normalization:Enabled=false` (ADR-37).

**Note per la review indipendente di sicurezza.** Provenienza: pacchetti NuGet ufficiali `OpenCvSharp4` e `OpenCvSharp4.official.runtime.linux-x64.slim` 4.13.0.20261107, Apache-2.0, repository shimat/opencvsharp commit b814c38, hash dei nupkg in ADR-37, versioni bloccate nei lock file e restore `--locked-mode`. Isolamento del decoder: nessuna chiamata a `imgcodecs` (`grep -rnE "ImRead|ImDecode|ImWrite|VideoCapture" src/backend` non trova nulla); OpenCV riceve solo pixel del derivato già verificato per hash e decodificato da SkiaSharp, e l'uscita è ricodificata da SkiaSharp. Limiti: lato minimo 64 px, `MaxPixels` 6 MP prima di ogni lavoro nativo, uscita ≤ 2400 px di lato e ≤ pixel del derivato, maschera a 800 px, `SetNumThreads` fisso, un'analisi per processo, `Mat` rilasciate con `using` (test di memoria). Endpoint: stessa policy Workspace e filtro di workspace su immagine e geometria, CSP `default-src 'none'; sandbox`, `nosniff`, 404 uniforme. Log: solo id, dimensioni, stato, motivo, tempi e tipo di eccezione, mai contenuti.

**Follow-up proposto a geo-links (non fatto, file non miei).** Per box esatti in spazio normalizzato: `ReceiptSegmentGeometry.CoordinateSpace/GeometryVersion` (additivi, assenti = Derivative) e `ReceiptFieldEvidence.NormalizedBox`, calcolato dal box letto prima della conversione ed esposto dal mapper. Finché non esistono, la UI usa solo `fromDerivative`.

## Ripresa
1. Review indipendente (sicurezza: dipendenza nativa, decoder, limiti; architettura: scelta dello spazio del derivato; qualità e test) su `feature/geo-normalize` (6 commit di codice e questo handoff, da bcaa78d).
2. Coordinatore: confermare la politica di scala, congelare la forma del contratto C sopra, poi integrare in `dev` (nessun push fatto).
3. review-ux/coordinatore: esportare `api-v1.json` da un'istanza di sviluppo, rigenerare il client, toggle originale/normalizzata con evidenze trasformate da `fromDerivative`.
4. G5 solo su richiesta del coordinatore (colonne `row_detector_version`/`rows_json` già presenti).

Non rifare: spike GEO-B, scelta della libreria, misure sui campioni reali (numeri sopra). Immagine locale `bbasket-api:g4` lasciata per la review; la baseline è stata rimossa. Checklist: diff riesaminato, test registrati, nessun segreto o dato reale nei commit, handoff committato, coordinatore da notificare con il report finale.
