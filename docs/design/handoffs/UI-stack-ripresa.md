# Handoff UI-STACK / stack / subagente

- Timestamp UTC: 2026-12-01T18:48Z.
- Parent session / task packet: coordinatore redesign UI, delega UI-STACK nella sessione Codex.
- Destinazione: `docs/design/handoffs/UI-stack-ripresa.md` nel worktree `bBasket-ui-c`. Il coordinatore ha ricevuto il riferimento via messaggio.
- Lock: `tests/smoke/ui/` e questo handoff, assegnati dal coordinatore. Orario UTC del claim non esposto.
- Autore: subagente stack. Modello ed effort effettivi non esposti. Nessuna escalation o subdelega. Metriche di utilizzo NOT AVAILABLE.
- Branch/worktree: `feature/ui-redesign-wc`, `C:\source\repos\babbubba\bBasket-ui-c`. HEAD iniziale `e78db1f`, commit tooling `c94c4f4`.
- Task: UI-STACK, supporto UI01–UI10 e prerequisito della verifica UI-G1. Stato proposto REVIEW, esecuzione runtime PENDING.
- Contesto consultato: `AGENTS.md`, `docs/INDEX.md`, board e LATEST generali in sola lettura, `UI-stack-wc.md`, `UI02-wb.md`, sezioni pertinenti di `DESIGN-SYSTEM.md`, `UI-UX-REDESIGN-1.0.md` e `AGENT-EXECUTION.md`. Contratti consultati su `e78db1f`, con route UI confermate dal coordinatore.

## Scope e risultato

| Criterio | Esito | Evidenza |
| --- | --- | --- |
| Compose AI fake su una sola porta loopback, immagini e risorse isolate | PASS statico | Modello Compose validato con variabili sintetiche, incluso bind ereditato `0.0.0.0` sovrascritto e origine pubblica sintetica sostituita da localhost. |
| Start, stop e ripresa dopo errori di stato, generazione segreti e provisioning | READY per verifica | Stato salvato prima delle operazioni Docker, scritture atomiche, credenziali persistenti prima di provisioning, probe HTTPS per entrambi gli account. Start/Stop NOT RUN. |
| Dati visuali sintetici via API reali | READY per verifica | `seed-ui-data.mjs` crea da protocollo API tre scontrini confermati, una bozza con PNG sintetico e job fake, negozi, prodotto/formato e osservazioni condivise con B. Esecuzione NOT RUN. |
| PNG 1440, 1920, 768, 390, 375 chiaro/scuro e report locale | READY per verifica | `capture-ui-shots.mjs` include route principali, login prima di inserire credenziali, ricerca catalogo/mercato, bozza per link profondo. Chrome e PNG NOT RUN. |

## Modifiche

`Start-UiStack.ps1`, `Stop-UiStack.ps1`, `UiStack.ps1` e `compose.ui.yaml` isolano lo stack per worktree. L'API è compilata dal worktree dello script quando manca il tag locale dedicato. L'opzione `-ApiBaseImage` adotta esplicitamente un'immagine locale compatibile. Lo stato usa `%LOCALAPPDATA%\bBasket\private\ui-redesign\stacks`. Stop conserva i volumi per default. Lo stop con `-RemoveVolumes` ritira lo stato solo dopo `down` riuscito. In questo modo il prossimo avvio genera risorse dedicate nuove.

`ui-stack-client.mjs` usa sessione HTTPS con CA specifica e Chrome con pin SPKI della foglia. `verify-ui-account.mjs` controlla readiness, sessione, workspace, capability e API. Seed e catture salvano file privati sotto il progetto sintetico. `README.md` documenta uso, prerequisiti e finestre di retry. Nessuna modifica ad API, schema, client di prodotto, board o LATEST. Commit con identità `babbubba`, senza push o merge.

## Test ed evidenze

| Comando / ID | Ambiente | Exit code | Esito / evidenza |
| --- | --- | --- | --- |
| `Parser::ParseFile` su tutti i `.ps1` UI | PowerShell 7.6.9 | 0 | PASS, tre file |
| `node --check` su tutti i `.mjs` UI | Node 26.13.0 | 0 | PASS, quattro file |
| `docker compose … config --format json`, asserzioni sui campi non sensibili | Docker Compose v5.6.1 | 0 | PASS, solo valori sintetici, bind loopback anche con `0.0.0.0` nell'ambiente, AI fake, origini locali e progetti/tag isolati. Nessun dump di config. |
| `git diff --cached --check` | worktree W-C | 0 | PASS |
| Verifica percorso Playwright già disponibile | `%LOCALAPPDATA%\bBasket\private\ui-redesign\tools\node_modules\playwright-core\index.mjs` | 0 | File presente |
| Build, Compose `up/down`, provisioning, seed, Chrome, UI-G1 | Windows / Fake | NOT RUN | Delega limitata a prove statiche per risorse disponibili e sessioni concorrenti. Nessun container, tag, rete, secret o artefatto creato in questa sessione. |

## Blocchi/rischi

L'integrazione Compose/Identity, la fixture e i selettori devono essere provati contro una build reale UI. Il test statico non verifica la presenza locale dell'immagine PostgreSQL con digest fissato né la disponibilità effettiva di banda/RAM per il build. Uno stage upload parziale può scadere dopo 24 ore e la chiave di mutazione scontrino dopo sette giorni. Per iniziare un ambiente nuovo conservare prima l'evidenza del progetto precedente. Usare il ramo UI come fonte dell'immagine API per l'accettazione. Lock di scrittura rilasciato al coordinatore.

## Ripresa

Quando il coordinatore autorizza l'esecuzione, seguire `tests/smoke/ui/README.md` dall'albero UI integrato. Avviare col tag applicativo dedicato da sorgente, eseguire il seed e catturare la baseline con `--baseline` o il redesign senza flag. Confrontare i PNG dei due temi e dei cinque viewport con i mockup applicabili del design system, gestire le anomalie del report e registrare exit code effettivi. La verifica statica non sostituisce la prova runtime.
