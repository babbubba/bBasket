# Handoff n/d / EV06a / subagent

- Timestamp UTC: 2026-12-03
- Parent session ID / task packet path: coordinatore EV / docs/handoffs/20261203-EV-packet.md (riga EV06a)
- Handoff file destination and transfer to coordinator (source + canonical path): docs/handoffs/20261203-EV06a-native-golden.md nel worktree bBasket-ev06a; il coordinatore lo porta nel percorso canonico
- Active lock paths / claimed UTC: nessuno
- Autore/role (coordinator/subagent): subagent
- Requested / actual model ID and effort (Unknown if not exposed), profile, routing reason: Luna high richiesto / Unknown (claude-sonnet-5-5 dichiarato dal runtime), lavoro circoscritto di soli test
- Escalation (prior attempts, cause, next model) / delegation count: nessuna / 0
- Usage metrics if exposed: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD (or uncommitted diff): feature/ev06a-native-golden in C:\source\repos\babbubba\bBasket-ev06a, start a59d86e, end = diff non committato
- Assigned task, R IDs, gate, owner: EV06a golden nativo (WP-F fase 0), R9, nessun gate
- Stato proposto: DONE candidate
- Handoff precedenti consultati: nessuno
- Spec/ADR e versione consultate: AGENTS.md, ADR-36, RECEIPT-EVIDENCE-PLAN (percorso nativo / WP-F fase 0), EV-packet

## Scope e risultato
Obiettivo: congelare il comportamento corrente della pipeline nativa LFM (receipt-layout-v1) come test di regressione golden, senza modifiche di produzione. Non-scope: modifica di codice produttivo, live AI, dati reali, board/LATEST.

Fatto: 6 fixture sintetiche (esercente fittizio, articoli e importi inventati; nessun contenuto di scontrini reali):
1. `table_desc_vat_price` tabella con intestazione DESCRIZIONE/IVA/PREZZO.
2. `table_with_quantity` tabella con colonna quantita', prezzo unitario, importo, riga con cella vuota, pagamento carta.
3. `footer_label_value_separate` testo semplice, etichetta e valore del footer in regioni di testo separate (totale, contanti, resto).
4. `multi_line_item` articolo su due righe (nome, poi quantita' x prezzo e importo).
5. `discount_negative` sconti con meno iniziale, meno finale e buono; include un evento con riferimento inesistente (L99) e un token fuori dai frammenti citati, per congelare anomalie e warning.
6. `two_tile_tall` segmento 1080x1920 letto in 2 tile con il vero `ReceiptTranscription.ReadAsync` e un provider finto che risponde OTSL nativo per tile (righe in sovrapposizione deduplicate dal merge).

Per ogni fixture sono congelati, in `tests/bBasket.Api.Tests/Extraction/Golden/`:
- `<n>.layout.json`: `AiReceiptLayout` (testo, ruolo, celle, bbox, qualita', Incomplete);
- `<n>.evidence.json`: frammenti e token di `Prepare` (id, forme, valori);
- `<n>.prompt.txt`: output di `Prompt` (prompt v5);
- `<n>.answer.json`: risposta canned dell'interprete (documentata come input, non e' output di produzione);
- `<n>.assemble.json`: `AiReceiptWireExtraction` di `Assemble` (righe, rettifiche, pagamenti, copertura, warning, anomalie).

Confronto esatto (stringa ordinale). Rigenerazione solo opt-in: `BBASKET_REGEN_GOLDEN=1` (default off), scrive nella cartella sorgente (via CallerFilePath); senza i file il test fallisce con istruzioni. I file sono UTF-8 senza BOM; i fine riga sono normalizzati a LF da ambo i lati e `Golden/.gitattributes` forza `eol=lf`. Un test aggiuntivo verifica che ogni file golden appartenga a una fixture.

Nota: le fixture 2, 3 e 6 contengono anomalie `UncoveredAmount` volute/naturali (importi stampati non citati), `footer` e `discount` mostrano anche warning: sono comportamento corrente congelato, non difetti del test. Dopo WP-F/WP-A ogni differenza va esaminata (solo nuovi esiti spaziali `AmountAssociation*` ammessi, vedi piano).

Acceptance: golden catturato su codice invariato (nessun file di produzione modificato) PASS; confronto esatto PASS; rigenerazione opt-in PASS; test esistenti su reader/assembler/transcription PASS.

## Modifiche
- `tests/bBasket.Api.Tests/Extraction/NativeLayoutGoldenTests.cs` (test + fixture + helper, namespace `bBasket.Api.Tests.Extraction`).
- `tests/bBasket.Api.Tests/Extraction/Golden/*` (30 file golden + `.gitattributes`).
- `tests/bBasket.Api.Tests/bBasket.Api.Tests.csproj`: `<None Include="Extraction/Golden/**" CopyToOutputDirectory="PreserveNewest" />`.
Nessun contratto o codice produttivo modificato. Nessun commit (diff non committato).

## Test ed evidenze
| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| rigenerazione: `BBASKET_REGEN_GOLDEN=1` + `dotnet test tests\bBasket.Api.Tests --filter FullyQualifiedName~NativeLayoutGolden` | SDK 10.0.403, workaround sotto | 0 | 7 PASS | golden creati |
| confronto: stesso comando senza variabile | idem | 0 | 7 PASS (6 fixture + controllo file orfani) | confronto esatto |
| `--filter` ReceiptLayoutReaderTests/ReceiptReferenceAssemblerTests/ReceiptTranscriptionTests/ReceiptLayoutJsonTests | idem | 0 | 74 PASS | esistenti invariati |
Non eseguita la suite completa (DB-backed) come da istruzione. Nessuna chiamata AI, tutto fake.

Workaround ambiente (fuori repo, global.json e nuget.config NON modificati): lo SDK pinned 10.0.404 non e' installato (solo 10.0.403) e il restore fallisce con NU1507. Comando usato: `dotnet "C:\Program Files\dotnet\sdk\10.0.403\dotnet.dll" test tests\bBasket.Api.Tests --filter ... "-p:NoWarn=NU1507" "-p:WarningsNotAsErrors=NU1507"`.

## Blocchi/rischi
- Il golden dipende dall'SDK/ordine del dizionario solo in modo marginale (le collezioni sono serializzate in ordine di inserimento).
- La risposta canned dell'interprete e' un input fisso: se cambiasse la firma dei record `AiReceiptEventRef`/`AiReceiptFactRef` serve aggiornare la fixture, non il golden.
- Se WP-F sposta i record `Fragment/Token/Evidence` in `ReceiptEvidence.cs`, il test compila ancora se restano interni con gli stessi nomi nel namespace `bBasket.Infrastructure.Extraction` (l'uso `ReceiptReferenceAssembler.Evidence/Fragment/Token` va adeguato).
- Ownership: nessun file occupato; nessun conflitto.

## Ripresa
Prossimo passo: il coordinatore rivede il diff, committa (staging per path) e integra; poi WP successivi eseguono `--filter NativeLayoutGolden` e confrontano. Non rigenerare i golden salvo modifica approvata e listata nel diff. Checklist: diff reviewed (da fare), tests recorded, secrets excluded (fixture sintetiche), handoff persisted, coordinator notified. Board/LATEST non toccati.
