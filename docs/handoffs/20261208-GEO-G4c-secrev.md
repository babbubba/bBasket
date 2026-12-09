# Handoff GEO-G4c-secrev / ri-verifica di sicurezza delle correzioni G4c / subagent revisore

- Timestamp UTC: 2026-12-08
- Parent session ID / task packet path: sessione del coordinatore (task packet inline: ri-verifica G4c sull'albero consolidato `829ec71`)
- Handoff file destination and transfer to coordinator (source + canonical path): scritto direttamente in `docs/handoffs/20261208-GEO-G4c-secrev.md` nel worktree di integrazione `integration-geo-safe`, non committato. Il coordinatore lo committa insieme a `docs/reviews/20261208-GEO-G4c-security-reverification.md`.
- Active lock paths / claimed UTC: nessuno
- Autore/role (coordinator/subagent): subagent, revisore di sicurezza indipendente in sola lettura
- Requested / actual model ID and effort (Unknown if not exposed), profile, routing reason: requested non indicato / actual claude-opus-5-5, effort Unknown; review critica di sicurezza
- Escalation (prior attempts, cause, next model) / delegation count: un tentativo precedente interrotto per limite d'uso, senza verdetto / 0 deleghe
- Usage metrics if exposed: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD (or uncommitted diff): checkout distaccato `review-sec-g4c` a `829ec71`, invariato tranne il file di sonda non tracciato `tests/bBasket.Api.Tests/Imaging/ZzSecRevProbe.cs`. Worktree di integrazione a `829ec71` con i due nuovi file non committati.
- Assigned task, R IDs, gate, owner: ri-verifica di M1, M2 e L1–L9 della [review G4](../reviews/20261207-GEO-G4-security-review.md) dopo la revoca parziale di G1/G2; owner revisore
- Stato proposto (DONE candidate / REVIEW / BLOCKED / INCOMPLETE): DONE candidate. Verdetto **APPROVE WITH RESIDUALS**.
- Handoff precedenti consultati: [G4c](20261207-GEO-G4c-review-fixes.md)
- Spec/ADR e versione consultate: ADR-37 (punti 1–12) in `docs/adr/DECISIONS.md` a `829ec71`; `docs/runbooks/operations.md` §7

## Scope e risultato

**Obiettivo.** Dimostrare, sul codice consolidato e con una sonda, che le correzioni G4c chiudono i modi di guasto. In particolare M2 con il tiling ripristinato e M1. Controllare anche:
- le migrazioni;
- l'endpoint normalizzato;
- le risorse su immagini ostili;
- la superficie OpenCV;
- i percorsi d'errore;
- log e dati salvati.

**Non-scope.** Correzioni di codice, commit, chiamate AI, foto reali, la demo.

**Criteri:**
- M1 PASS, con il residuo N1 di gravità bassa.
- M2 PASS: griglia di 2388 casi, 0 violazioni.
- L1–L9 PASS (L8 è solo documentale).
- Migrazioni PASS: up/down testato e nessuna modifica di modello pendente.
- Isolamento dell'endpoint PASS.
- Fuzz delle immagini ostili PASS: 0 eccezioni; il costo del rilevatore di righe è il residuo N2.

Il dettaglio per rilievo, con file e righe, è nella [ri-verifica](../reviews/20261208-GEO-G4c-security-reverification.md).

**Rilievi nuovi:**
- N1 (basso): `ResolvePinnedAsync` ricade sul derivato anche per errori transitori del database o dello storage, quindi i checkpoint diventano `CheckpointMismatch`. Riapre M1 attraverso il percorso d'errore.
- N2 (basso): il rilevatore di righe G5 impiega fino a circa 3 s per pagina in Debug, gira fuori dal lock nativo e non è annullabile.
- N3–N5 (informativi):
  - il test di guardia non copre le P/Invoke dirette `NativeMethods.imgcodecs_*`;
  - il limite di byte per l'oggetto normalizzato è di 15 MB in un punto e di 8 MB nell'altro;
  - commento, ADR §10 e handoff G4c citano ancora i tagli rimossi.

## Modifiche

Nessuna modifica al codice prodotto.

File scritti:
- `docs/reviews/20261208-GEO-G4c-security-reverification.md` (nuovo);
- `docs/handoffs/20261208-GEO-G4c-secrev.md` (questo).

Il file di sonda non tracciato resta solo nel checkout di revisione, che è usa e getta.

## Test ed evidenze

| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| `dotnet build tests/bBasket.Api.Tests/bBasket.Api.Tests.csproj -c Debug` | .NET 10.0.15 | 0 | 0 avvisi/errori | — |
| sonda `ZzSecRevProbe` (4 test) | Debug, senza DB | 0 | 4/4 | M2 0 violazioni su 2388; M1 ricaduta con DB irraggiungibile (N1); rotazione: >15° → `edge_angle`; fuzz 720 casi, 0 eccezioni, analizzatore ≤ 534 ms, righe ≤ 2975 ms, picco 786 MB |
| filtro Imaging + `ReceiptExtractionTests` + `MigrationTests` + `AmountAttestationAuditTests` + `ReceiptTranscription` + `ReceiptStorageTests` + `AuthorizationMatrixTests` con `BBASKET_TEST_POSTGRES` | PostgreSQL 18.7, container usa e getta su loopback | 0 | 128/128 | — |
| `dotnet ef migrations has-pending-model-changes` | dotnet-ef 10.0.15 | 0 | nessuna modifica | — |
| `docker run` / `stop` / `rm` di `bbasket-secrev-pg-20261208` | Docker locale | 0 | container creato e rimosso | — |

**Non eseguiti:**
- suite completa (fuori ambito);
- misure in Release;
- immagini reali e AI (vietate).

Tutti i test sono offline, con fake e immagini sintetiche.

## Blocchi/rischi

Nessun blocco. Rischi residui (dettaglio nella review):
- N1: perdita esplicita di segmenti pagati se il database ha un errore transitorio fra due tentativi.
- N2: CPU per pagina del rilevatore di righe con contenuto ostile.

Nessun file ancora occupato. Il container è stato rimosso e la demo `bbasket_dev-*` non è stata toccata.

## Ripresa

1. Il coordinatore committa i due documenti e aggiorna board e LATEST.
2. Correzioni facoltative, da assegnare a geo-normalize:
   - N1: in `ReceiptPageNormalizer.ResolvePinnedAsync` far propagare le eccezioni di infrastruttura;
   - N3: estendere `OpenCvBannedApiTests` a `OpenCvSharp.Internal.NativeMethods.imgcodecs_*` e `videoio_*`;
   - N5: allineare commento e ADR §10 al piano attuale.
3. Misurare N2 in Release.

Da non rifare: la griglia M2 e il fuzz. Il codice della sonda è nel checkout di revisione; se serve conservarlo, copiarlo come `.txt` in `docs/reviews/20261208-GEO-probes/`.

Checklist:
- diff rivisto;
- test registrati;
- segreti esclusi (password del container solo locale e non riportata);
- handoff persistito;
- coordinatore notificato tramite il report finale.
