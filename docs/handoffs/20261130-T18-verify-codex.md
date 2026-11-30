# Handoff M2-LIVE / T18 / verifica live

- Timestamp UTC: 2026-11-30, 20:19 UTC.
- Parent session e task: M2-LIVE, [T18](../execution/tasks/M2.md#t18).
- Destinazione: questo file nel worktree T18, da integrare dal coordinatore.
- Lock: `tests/smoke/live-sparky/` e questo handoff, assegnati il 2026-11-30.
- Autore: t18_verify, subagente. Modello richiesto Sol/low, effettivo non esposto. Nessuna delega o escalation, metriche d'uso non disponibili.
- Branch/worktree: `codex/t18-live`, `bBasket-t18`. HEAD iniziale e di checkpoint `8efedbc`, modifica non committata. Board, puntatore all'ultimo checkpoint e codice vision sono modificati in parallelo dagli owner assegnati.
- Requisiti: R-02, R-04, R-08, R-11, R-12. G0a, G0b e G1 PASS sulla board. T18 IN_PROGRESS e G2 PENDING.
- Stato proposto: INCOMPLETE. Entrambe le prove del wire compatto raggiungono la revisione con tre righe semantiche e intestazione non verificata. Il secondo run usa lo schema strict finale. G2 PENDING.
- Consultati: [evidenza live precedente](../evidence/T18-live-pwa.md), [handoff live precedente](20261130-T18-live-coordinator.md), [misura T02](../evidence/20261130-T02-T18-bbox.md), [M2](../execution/tasks/M2.md#t18), [Rilevamento duplicati e quadratura](../spec/04-receipts.md), [gate](../spec/08-quality-release.md).

## Scope e risultato

- Prerequisiti locali PASS. Docker client/server 29.9.2, Compose 5.6.1, Node 26.13.0, Chrome e Playwright Core 1.65.1. Playwright installato in directory temporanea. Al controllo il bind loopback 58461 era libero e la subnet proposta non era presente nelle reti Docker.
- Fonte privata PASS. Nel profilo locale ignorato del worktree dev sono presenti configurazione, file chiave, helper di selezione e una JPEG. Il sidecar corrisponde alla struttura documentata e contiene 22 box per l'immagine a 1536 × 2048. Foto e annotazioni si usano solo nei percorsi autorizzati.
- Build, provisioning e selezione del provider PASS sullo stack isolato. Login PWA e upload completato con HTTP 202. Il primo run live è validato e raggiunge la revisione dopo 87 s. Tutti i 25 frammenti hanno box valide. Corrispondenze congiunte testo e box 19/22 a IoU 0,50 e 14/22 a IoU 0,75, stessi conteggi con sola geometria. Le 3 righe semantiche hanno importi ed evidenza visualizzabile. Tutte le 3 selezioni evidenziano i riquadri.
- Anche il run con schema strict finale ha 25/25 frammenti con box valide. Corrispondenze congiunte testo e box 17/22 a IoU 0,50 e 14/22 a IoU 0,75. Sola geometria 18/22 e 14/22 rispettivamente. Le tre righe semantiche hanno importi e riquadri evidenziati.
- In entrambi i run il provider dichiara copertura completa e propone data, totale e valuta con cinque evidenze fiscali. Il mapper non verifica l'intestazione (`UnverifiedFiscalHeader`). Le tre righe semantiche sono presenti già prima del mapper. Quadratura «Da verificare» con quattro problemi, conferma normale disabilitata e attestazione di copertura assente. Conferma, ledger pubblicato, storico del confermato, decisione duplicato, crash/retry e smoke fake/manuale del nuovo codice NOT RUN. Il fake/manuale T17 copriva già la decisione duplicato in un caso sintetico con fingerprint completo.

## Modifiche

- `Start-LiveStack.ps1` ferma il flusso su exit non zero dei comandi nativi e fissa l'origine dello stack isolato al loopback.
- `receipt-live.mjs` riporta misure aggregate della revisione e usa il sidecar facoltativo per l'abbinamento uno-a-uno a IoU 0,50 e 0,75, con testo a spaziatura normalizzata e con sola geometria. Le eccezioni registrano fase e stato, senza messaggi di browser. Lo smoke headless termina dopo le misure e segnala conferma/storico NOT RUN con exit 1. Con `--interactive` apre Chrome visibile e registra l'esito della conferma eseguita durante la revisione umana. Le schermate reali e le motivazioni testuali rimangono fuori dagli artifact.
- Il runner temporaneo PowerShell usa i riferimenti locali e registra solo risultati sanitizzati. Il diff dello smoke non cambia codice produttivo o contratti.

## Test ed evidenze

| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| `docker version`, `docker compose version`, `node --version` | Windows | 0 | PASS | Versioni sopra |
| `npm install --prefix <scratch> --no-audit --no-fund playwright-core@1.65.1` | Directory temporanea | 0 | PASS | Modulo installato |
| `node --check` per smoke live, SPKI e helper privato | Node 26.13.0 | 0 | PASS | Sintassi verificata |
| Parser PowerShell per Start-LiveStack e runner temporaneo | PowerShell | 0 | PASS | Sintassi verificata |
| `git diff --check -- tests/smoke/live-sparky` | Worktree T18 | 0 | PASS | Nessun errore whitespace |
| Test sintetico delle misure IoU, con testo duplicato e box assente, e lancio Chrome | Node 26.13.0 e Playwright Core 1.65.1 | 0 | PASS | Helper temporaneo fuori repo |
| Start-LiveStack build, avvio e provisioning | Progetto Compose isolato | 0 | PASS | Progetto e immagini univoci |
| Selezione modello via helper privato | Stack HTTPS locale con Sparky | 0 | PASS | Discovery e selezione per gli specialisti |
| Login, upload, estrazione e revisione PWA, run 1 | Chrome headless, stack locale live | 1 | Revisione raggiunta, conferma NOT RUN | Upload 1.644 ms, provider Validated 84.710 ms e 3.368/3.436 token in/out, 87 s fra HTTP 202 e revisione |
| Lettura aggregata PostgreSQL del primo run | Stack isolato | 0 | PASS diagnosi | `UnverifiedFiscalHeader`, 5 evidenze fiscali e 3 righe semantiche in input al mapper. Nessuno snapshot pubblicato trovato |
| Rebuild dell'API e restart di web, schema strict finale | Stesso progetto isolato | 0 | PASS | Login e upload 202 al run 2 |
| Login, upload, estrazione e revisione PWA, run 2 | Chrome headless, stack locale live | 1 | Revisione raggiunta, conferma NOT RUN | Upload 1.584 ms, provider Validated 59.603 ms e 3.367/3.459 token in/out, 63 s fra HTTP 202 e revisione |
| Lettura aggregata PostgreSQL dopo entrambi i run | Stack isolato | 0 | PASS diagnosi | Entrambi `UnverifiedFiscalHeader`, nessun `InvalidFragmentReference`, 0 revisioni pubblicate, 0 componenti Counted |
| `docker compose --project-name <progetto-isolato> down --volumes --remove-orphans` e rimozione soli tag e segreti generati | Stack isolato | 0 | PASS | Verificati zero container, reti, volumi, tag e assenza credenziali generate |

## Blocchi/rischi

- Il duplicato fiscale richiede data, numero, totale, valuta e identità del negozio (ID oppure nome e indirizzo). Ripetere solo i byte della JPEG può provare deduplica della sorgente/retry, senza provare il candidato fiscale. Per la decisione a fine prova, verificare gli input a vista e riconciliare il draft con il dato stampato prima di usare la decisione UI.
- Il ledger va verificato sul nuovo snapshot pubblicato nello stack dedicato. Il conteggio esatto dipende dalla revisione realmente confermata. Tenere separati componenti Counted e informativi, controllare unicità degli eventi e quadratura. Salvare solo conteggi e booleani.
- Il crash/retry richiede evidenza a parte con smoke fake/manuale, storage e Quartz. Gli stack preesistenti restano fuori ambito.

## Ripresa

1. Dopo conferma del wire da parte del coordinatore, avviare in PowerShell `Start-LiveStack.ps1 -SparkyProfileDirectory <profilo> -Scratch <scratch>` e conservare in privato l'identità Compose, le variabili e l'account sintetico. Salvare il risultato non sensibile di ogni comando e l'exit code.
2. Impostare `NODE_EXTRA_CA_CERTS` alla CA isolata e invocare l'helper privato di selezione. Impostare `SPKI` calcolandolo con `spki.mjs` e invocare `node tests/smoke/live-sparky/receipt-live.mjs <origin> <account> <photo> <playwright-module> <result.json> <sidecar>`. Per il percorso con conferma usare `--interactive` in un terminale. In alternativa aggiungere `--resume` dopo il sidecar, conservando il risultato privato originale, per riaprire lo stesso draft senza nuova inferenza. Verificare a vista campi, righe, copertura e quadratura prima della conferma.
3. Eseguire una query con `docker compose --project-name <progetto-isolato> exec -T postgres psql --user basket_migrator --dbname basket`. Unire `personal.receipts` via `published_revision_id` a `personal.receipt_revisions` e `personal.economic_components` via `snapshot_id`, `receipt_id`, `workspace_id` e `is_published`. Confrontare conteggio Counted ed eventi distinti, somma con dovuto e assenza di una seconda pubblicazione dopo la decisione duplicato. Pubblicare solo l'esito aggregato.
4. Verificare retry/crash e duplica con i test mirati o lo smoke sintetico, registrando esiti indipendenti. Far valutare al coordinatore evidenze, stato T18 e gate.

Checklist di chiusura: diff verificato, comandi registrati, dati privati esclusi, handoff persistito e coordinatore notificato. Lock dello smoke rilasciato.
