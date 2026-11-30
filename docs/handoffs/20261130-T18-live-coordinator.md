# Handoff M2-LIVE / T18 / coordinator

- Timestamp UTC: 2026-11-30 (fine giornata, sessione interrotta dall'utente).
- Parent session ID / task packet path: coordinatore Claude Code subentrato a Codex dopo esaurimento token. Task [T18](../execution/tasks/M2.md#t18).
- Handoff file destination: questo file, nel worktree `bBasket-t18`; il coordinatore successivo integra su `dev` e aggiorna TASKBOARD e LATEST.
- Active lock paths / claimed UTC: M2-LIVE, `codex/t18-live`, live PWA validation e compatibilità provider (TASKBOARD).
- Autore/role: coordinator, con un subagente per la prova live (vedi sotto).
- Requested / actual model ID and effort: coordinatore Sonnet 5.5; subagente Sonnet, effort alto. Metriche di consumo NOT AVAILABLE.
- Escalation / delegation count: 1 delega (prova live PWA su Compose isolato).
- Branch/worktree, start HEAD, end HEAD: `codex/t18-live` in `C:\source\repos\babbubba\bBasket-t18`. Start `513d186` (= `dev` = `origin/dev`). Commit `7c30b3c` (contratto compatto) più modifiche non committate del subagente (vedi Modifiche).
- Assigned task, R IDs, gate: T18, R-02,R-04,R-08,R-11,R-12, G2.
- Stato proposto: **INCOMPLETE / BLOCKED su qualità estrazione live**. G2 NON superato. Il percorso PWA fino all'estrazione live funziona; conferma, ledger e persistenza non raggiunti perché l'estrazione reale restituisce poche righe e intestazione non verificata.
- Spec/ADR consultate: 04-receipts, 05-ai-harness, T02-T18-bbox (evidenza), T17 handoff.

## Scope e risultato

Obiettivo: rendere il contratto `receipt-extract-v1` compatibile con Qwen3.5-35B-A3B su Sparky riusando i risultati del probe `bbox_2d`, ridurre token e latenza, completare il primo scontrino reale via PWA (G2).

Fatti verificati:
- Il contratto completo falliva live per due cause vere: box 0–1000 invece di 0–1, `localDate` in formato stampato (`GG-MM-AAAA`). Gli errori `type` su stringhe valide sono rumore degli `anyOf [string,null]`.
- Nei frammenti il modello leggeva `evidence` come evidenza per campo (`merchant.legalName`, `Unreadable`): schema ambiguo.
- Soluzione: frammento = `rawText` + `bbox` diretto (`bbox_2d`, interi 0..1000 o null). Conversione al box normalizzato canonico nel confine del provider (`AiBoundingBoxJsonConverter`, solo sull'output del modello). Box invertito/degenerato → box a dimensione zero, scartato da `ToOriginal` con warning `InvalidBoundingBox`; fuori griglia o malformato → `InvalidSchema`. Evidenza su righe/rettifiche/pagamenti limitata a `[]` (`maxItems 0`). Il PWA ricava il collegamento riga→frammenti dal ledger (`EconomicEvidence`), non dall'evidenza AI della riga.
- Prompt: data ISO esplicita, box in `bbox_2d`. Timeout provider 180 s (harness, `NetworkTimeout`, `HttpClient.Timeout`), perché una pagina intera richiede 60–120 s su Sparky condiviso.
- Probe live (foto reale 1536×2048, 22 righe annotate, `--no-thinking`) con il contratto compatto: schema completo valido, 21 frammenti, 0 box mancanti, 2.896 token output (da 5.843), 18/22 righe a IoU ≥ 0,5 (precisione 0,857, richiamo 0,818), solo 6/22 a IoU ≥ 0,75 (nativo: 19). `coverage_complete=False` dichiarato dal modello (exit 1 del probe).
- Confronto modelli (una pagina, stesso probe): **LFM2.5-VL-3B-GGUF**: schema completo 18,6 s ma 1 frammento su 22; nativo 10 s, 21 frammenti ma 3/22 testo+box esatti, 11/22 solo geometria. Non adatto a ReceiptExtractor; candidato eventuale per altri specialisti (M3). Qwen resta il default.
- Sparky può essere usato da un altro programma: la latenza varia molto (45–116 s per pagina). Non è un difetto dell'app.

Non verificato da me: flusso PWA → Sparky → revisione → conferma → persistenza live (delegato). Vedi sezione seguente.

## Prova PWA live (subagente, Sonnet/alto, ~62 min, 96 tool call)

Fonte completa e comandi per ripeterla: [T18-live-pwa.md](../evidence/T18-live-pwa.md), script in `tests/smoke/live-sparky/` (`Start-LiveStack.ps1`, `receipt-live.mjs`, `spki.mjs`). Stack Compose isolato, già rimosso (progetto, volumi, immagini, cartella segreti).

| Passo | Esito |
|---|---|
| 1 build, avvio stack, provisioning account | PASS |
| 2 API nel container raggiunge Sparky, 4 selezioni versionate | PASS (`verify-sparky-compose.mjs`) |
| 3 PWA: login, "Acquisisci foto", upload 202, elaborazione Quartz | PASS; estrazione live con esito utile **FAIL**: 1 run su 8 validato (run 5) |
| 4 revisione, conferma, storico, ledger, duplicato | **NON raggiunto** |
| 5 metriche dai log API | PASS: provider 62–72 s/chiamata, nessun 429/5xx/timeout |

Run 5 (il solo validato): 20/20 frammenti con box, 3 righe su 22 attese, tutti i frammenti `kind=Other`, tutte le evidenze `readStatus=Unreadable` → il mapper scarta data, totale e valuta (`UnverifiedFiscalHeader`); quadratura "Da verificare", conferma non abilitata. La UI evidenzia 20 riquadri per 3/3 righe, quindi il collegamento riga→box funziona. Token run 2–5,7–8: 3.330–3.490 in, 3.458–4.285 out.

Difetti trovati (correzioni nel worktree, NON committate prima di questo handoff):
1. Thinking di Qwen: consumava il budget → `Truncated` (run 1, 163 s). `DisableThinkingHandler`, attivabile con `Ai:Sparky:DisableThinking` (default false); va impostato nel profilo privato `.local-dev/sparky.env` (`Ai__Sparky__DisableThinking=true`).
2. `InvalidSchema` cieco: nuovo `AiFailure.Detail` (keyword, percorso, tipo/lunghezza, maschera cifre/lettere, mai valori) loggato dall'harness.
3. Data `gg-mm-aaaa`: il modello ignora l'istruzione ISO e il server non applica `pattern`; prompt corretto (il run 5 passa).
4. Run 6–8: le istruzioni aggiunte su kind/readStatus/righe hanno dato prima `Truncated` a 4096 token, poi `InvalidSchema` (limite alzato a 8192): il modello scrive `vatRate` come "NN%" e riempie `evidence` oltre `maxItems`. **Lo stato attuale del prompt nel worktree non produce un risultato validato**; il commit 7c30b3c invece sì (run 5).

Diagnosi del coordinatore (ipotesi, non verificata): il probe riusciva (21 frammenti) perché il suo prompt pre-compila a vuoto merchant/document/lines/adjustments/payments e chiede solo localizzazione; l'estrazione reale chiede in una sola chiamata trascrizione + box + struttura semantica + evidenze per campo, troppo per Qwen3.5-35B-A3B con schema strict non applicato dal server (`pattern`, `maxItems` ignorati). Il modello tende a scegliere l'ultimo valore degli enum (`Other`, `Unreadable`).

Opzioni per riprendere (la A tocca la forma dell'harness per uno specialista: confermare con l'utente prima, AGENTS.md):
- **A (consigliata): due chiamate per segmento.** (1) trascrizione + `bbox_2d` con lo schema nativo compatto (provato: ~45 s, ~1,3k token, 18–19/22 righe localizzate, testo esatto); (2) solo testo, senza immagine: riceve i frammenti e produce merchant/document/lines/adjustments/payments con `fragmentIds`, molto più veloce e senza box. I box restano quelli della chiamata 1; il mapper T14 non cambia. Budget chiamate del job da portare a 2 per segmento.
- **B (più economica, da provare prima):** togliere dal wire format `readStatus` (derivarlo nel mapper: `Exact` se il testo stampato è contenuto nei frammenti) e `kind` dagli enum scelti dal modello (derivare `kind` in modo deterministico o riordinare l'enum con il valore neutro per primo/ultimo secondo il comportamento osservato), vincolare `vatRate` a numero, e ridurre `evidence` a campi essenziali (total, localDate, merchant). Poi ripetere il run live.
- Non reinserire le frasi su kind/readStatus del run 6–8 senza B.
## Modifiche

- Committato `7c30b3c`: `AiBoundingBoxJsonConverter` (nuovo), `AiHarness` (converter in `OutputJson`, `ProviderTimeout` interno 180 s), `AiTypes` (`AiReceiptFragment.Bbox` al posto di `Evidence`), `AiContracts` (istruzioni), `ReceiptExtractorStage` (prompt), `ReceiptExtractionMapper` (box e evidenza dal frammento; evidenza solo se c'è un box), schemi `receipt-extract-v1.json` e `nutrition-extract-v1.json` (`$defs/bbox`), `AiProviders`/`AiRegistration` (timeout), test `AiHarnessTests` e `ReceiptExtractionTests` (writer `bbox_2d` per i fixture), probe `docs/evidence/T02-vision-probe.cs` (lettura `bbox_2d`, diagnostica dei percorsi di errore schema senza valori).
- Committato in WIP dopo il report del subagente (vedi git log), da rivedere con `git show`: diagnostica sanitizzata degli errori di schema (`AiFailure.Detail`, percorso + tipo + maschera cifre/lettere, mai testo), prompt data più esplicito, opzione `DisableThinking` (`AiDeployment`, handler in `AiRegistration`/`AiProviders`), test relativi. Più eventuali altri file e script di smoke live: controllare `git status`.
- Contratti cambiati: wire format dei box (array `bbox_2d`); `AiReceiptFragment` ora ha `Bbox`. Consumer: mapper T14 (aggiornato). API/DTO e frontend invariati (box normalizzati nell'API).
- Correzione utente `deploy/local/Initialize-LocalDev.ps1` (percorsi relativi PowerShell): presente su `dev` (513d186), preservare.

## Test ed evidenze

| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| `dotnet test tests/bBasket.Api.Tests` (60 test, PostgreSQL 18 fresco) | .NET 10.0.403 da `%TEMP%`, restore con `--source https://api.nuget.org/v3/index.json` | 0 | 60/60 PASS dopo 7c30b3c | questo handoff |
| idem con DB riusato | stesso | 1 | FAIL atteso: `AiConfigurationHttpTests` assume DB vuoto (versione `fake-v1`) | limite del test, non regressione |
| `AiHarnessTests` dopo timeout | stesso | 0 | 19/19 PASS | — |
| probe `--live-bbox` Qwen, 3 run intermedi + finale | Sparky reale | 1 | schema valido solo all'ultimo; metriche sopra | sezione Scope |
| probe `--live-bbox` / `--live-bbox-native` LFM2.5-VL-3B | Sparky reale | 1 / 0 | confronto sopra | — |
| probe `--fake-bbox`, `--fake` | locale | 0 | PASS | — |
| flusso PWA live su Compose isolato (8 run) | Docker Compose, Sparky reale | n/a | passi 1,2,5 PASS; 3 parziale (1/8 validato); 4 NON raggiunto | T18-live-pwa.md |
| `AiHarnessTests` + `ReceiptExtraction` con le modifiche del subagente | .NET 10.0.403 da `%TEMP%` | 0 | 21 PASS, 5 ignorati (richiedono PostgreSQL); suite completa NON rieseguita dopo le sue modifiche | riepilogo subagente |

Non eseguiti: suite frontend, smoke browser fake (già PASS in T17, non toccati), G2 non valutato.

## Blocchi/rischi

- Qualità box: 6/22 a IoU ≥ 0,75 con l'estrazione completa contro 19 col formato nativo; accettabile per evidenze "stimate", da rivalutare con più foto. Non introdurre OCR.
- Sparky condiviso: latenza variabile; budget 180 s per chiamata, deadline job 10 min.
- La copertura viene dichiarata incompleta dal modello su questa foto: verificare nel flusso PWA (attestazione di copertura).
- Stato Docker rilevato a fine sessione: i container `bprojects-*` (progetto dell'utente) risultano fermi da pochi minuti e `bbasket-local-*` da ore; non fermati da noi (il subagente ha toccato solo il proprio progetto, rimosso). Non avviarli né rimuoverli senza l'utente. Risorse temporanee: il container di test `bbasket-t18-pg` è già stato rimosso a fine sessione (era l'unico creato dal coordinatore); per rieseguire i test DB crearne uno nuovo. Storico: container `bbasket-t18-pg` (PostgreSQL di test, porta 55432, database `t18b`; è mio, rimuovere con `docker rm -f bbasket-t18-pg`). **Non toccare** `bbasket-t16-postgres` (preesistente, non creato dal coordinatore) né il progetto `bprojects`. Lo stack del subagente `bbasket-t18-live-*` va rimosso dal subagente; se è ancora in `docker compose ls`, `docker compose --project-name <nome> down --volumes --remove-orphans` solo su quello.
- Ambiente: SDK locale 10.0.403 ≠ pin 10.0.404 (global.json); eseguire `dotnet` da `%TEMP%`. Su questa macchina esiste una sorgente NuGet globale `github` che causa NU1507 con CPM: usare `--source nuget.org` nel restore.
- Il branch `codex/t18-live` non è ancora su `dev`; `main` ha `AGENTS.md` modificato e `.codex/` non tracciato (preesistenti, non toccati).

## Ripresa

1. `git -C C:\source\repos\babbubba\bBasket-t18 status` e `diff`; leggere `docs/evidence/T18-live-pwa.md`.
2. Rivedere il diff del subagente, rieseguire `AiHarnessTests` e la suite completa (DB fresco), committare, `git merge` in `dev` (worktree `bBasket-dev`), push `origin dev`, verificare CI (`gh run list --branch dev`).
3. Se il flusso PWA è PASS: T18 DONE con evidenza, valutare G2 (personal-only, unknown product/store permitted, nessun claim di mercato), aggiornare TASKBOARD e `LATEST.md`.
4. Poi M3: T19 (retailers) e T20 (catalogo/tassonomia) in worktree separati; migrazioni EF serializzate per evitare conflitti; T21 dopo entrambi; T22/T23 AI in parallelo dopo T21/T20; T24 curator; T25 orchestrazione; T26 UI e G3. Politica subagenti dell'utente: Haiku/basso per housekeeping, Sonnet basso/medio per implementazioni, Sonnet alto per integrazioni, Opus solo per problemi architetturali o di sicurezza.
5. Non rifare: probe Qwen live, confronto LFM, diagnosi dei due errori di schema, prova su DB riusato.
6. Pulizia dopo integrazione: rimuovere `bbasket-t18-pg`, worktree `bBasket-t18` e branch `codex/t18-live` solo dopo merge su `dev`, push e CI verde.

Checklist: diff reviewed NO (subagente; scansione segreti/IP/percorsi foto eseguita: pulita), tests recorded SÌ, secrets excluded SÌ, handoff persisted SÌ (da committare), coordinator notified n/a.
