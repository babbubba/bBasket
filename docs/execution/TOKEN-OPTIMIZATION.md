# Efficienza, contesto e toolchain Windows — T01

> Nota 2026-12-02 (decisione del committente): il risparmio di token e crediti NON è più un vincolo per le sessioni agent. Questo documento è solo guida di efficienza: evitare letture e lavoro ridondanti, ma mai a scapito di verifiche, profondità di review, adeguatezza di modello/effort o test (integrazione, regressione, end-to-end, browser desktop e mobile). Dove i limiti sotto (output, handoff, skill catalog, concorrenza) confliggono con la qualità della verifica, prevale la qualità.

Obiettivo: massimizzare funzionalità accettate e qualità verificata, evitando lavoro ridondante. [Routing](AGENT-ROUTING.md) disciplina assegnazioni. Nessun ulteriore framework di orchestrazione.

## Contesto e output
Coordinator legge AGENTS/INDEX/board/LATEST e soltanto sezioni rilevanti dei documenti. Worker usa task packet con puntatori esatti e predecessor handoff, non copia di spec/chat. Usare rg, lettura per righe, git diff --stat/diff -- path, escludere node_modules/bin/obj/.git/build/cache/log; non rileggere file invariati. Riutilizzare worker su task correlati quando contesto ancora utile; nuovo worker per dominio diverso o contesto saturo. Non polling frequente. Nessun dump di log/file nel risultato; handoff con esiti, commit, file, blocker, prove e riferimenti, riepilogo indicativo 300–500 parole. Tool output iniziale 4000 token per singolo output conservato, skills catalog 2000, verbosity low se supportato; sono default di igiene, non cap: aumentare liberamente quando servono prove o analisi più profonde. Non ridurre artificialmente context window/auto compact. Prima di compaction/interruzione/stop checkpoint, board, handoff, HEAD/diff; LATEST una pagina. Salva log estesi localmente con redazione, non committare raw privati; evidenze pubbliche sintetiche, exit code e failure non nascosti.

## Bootstrap Codex locale
T01: verificare versione effettiva CLI/Desktop, help, schema/documentazione e supporto config locale trusted, modelli, effort, spawn/wait/close, profili e hook. Riferimenti: https://learn.chatgpt.com/docs/config-file/config-reference ; https://learn.chatgpt.com/docs/config-file/config-sample ; https://learn.chatgpt.com/docs/agent-configuration/subagents ; https://learn.chatgpt.com/docs/hooks .
Preparare .codex/config.toml e .codex/agents/ (worker-light, worker-standard, worker-complex, visual-specialist, expert-reviewer) **durante T01**, solo chiavi supportate e IDs verificati. Template di intenti (non file installato, non garantito per build locale):
```toml
model = "gpt-6.2-sol"
model_reasoning_effort = "medium"
model_verbosity = "low"
tool_output_token_limit = 4000
[agents]
enabled = true
max_concurrent_threads_per_session = 3  # default iniziale, alzare quando ci sono lavori indipendenti con ownership distinta
default_subagent_model = "gpt-6.2-sol"
default_subagent_reasoning_effort = "medium"
[skills]
max_context_tokens = 2000
```
Coordinatore Astra selezionato esplicitamente dall'app o CLI verificata (preferenza `codex -m gpt-6.2-astra -c 'model_reasoning_effort="medium"'`); non forzare modello principale non disponibile. Profilo worker-light può ridurre apps/plugins/memories/skills se supportato e se task non richiede (igiene, non risparmio obbligato); non alterare sandbox/approval/trust né credenziali. Profili sono livelli di capacità, non domini rigidi. Prova delega piccola e handoff, registra requested/actual model/effort se osservabili; se richiede riavvio, checkpoint e riprendi; se supporto assente fallback seriale documentato. Non scaricare orchestratori o cambiare config globale. Non copiare WindowsApps, percorsi home, plugin aziendali, notifiche, node_repl/CUA o secret dell'utente nel repo. Non presumere che CLAUDE_CODE_USE_POWERSHELL_TOOL influisca su Codex.

## Skill/plugin selettivi
Per progetto, se supportato, mantenere .NET pertinenti (dotnet, advanced, ai, aspnetcore, data, msbuild, nuget, test), android-skills, microsoft-docs/Context7 su domanda precisa, browser/visual-app-skills per UI. Disabilitare nel solo progetto plugin non pertinenti (MAUI, WinForms, Aspire, documents/PDF/spreadsheets/presentations/template-creator, plugin aziendali Italcom); ECC e promptfoo non default, verificare hook SessionStart/overhead e conflitti, usare solo a necessità. Non rimuovere plugin globali né rompere browser/CUA/notify generati dall'app. Non invocare skill/MCP quando CLI è più diretta. Skill catalog budget non esclude accesso puntuale ai documenti né l'uso di skill/plugin utili a review, sicurezza, qualità e test. Nessun accesso a repo aziendali per bBasket senza autorizzazione.

## CLI Windows
Preferire PowerShell 7 (`pwsh -NoLogo -NoProfile`), Python stdlib per parsing/controlli, Git/gh, rg, dotnet, npm, Docker, adb e Playwright. Inventario T01:
```powershell
Get-Command pwsh, python, git, gh, rg, dotnet, npm, docker, adb -ErrorAction SilentlyContinue | Select-Object Name, Source
```
Verificare versioni e gh auth status senza esporre token; non registrare path personali pubblicamente. Riutilizzare tool installati, non reinstallare per inerzia. gh per PR/CI (output selettivi `gh pr list --base dev --json number,title,headRefName`, `gh run list --limit 5`, `gh run view <id> --log-failed`); no MCP GitHub aggiuntivo se inutile. Git worktree separati, path Windows corretti, no reset/clean/force. PowerShell exit code catturato subito dopo comando nativo:
```powershell
$log = Join-Path $env:TEMP ("bbasket-build-" + [guid]::NewGuid() + ".log")
dotnet build --verbosity quiet --nologo *> $log
$result = $LASTEXITCODE
if ($result -ne 0) { Get-Content $log -Tail 30 } else { "BUILD OK" }
exit $result
```
Esempio da adattare a progetto/working dir e redazione: output di errore potrebbe contenere segreti; filtrare prima di esporlo, non pubblicare raw, preservare exit code. Non ripetere build identiche senza modifiche; eseguire i test necessari (integrazione, regressione, end-to-end) e prima di gate le prove richieste.

## Utility deterministiche e hook
T01 crea solo bootstrap minimo utile (check-environment.ps1, check-plan.py/task-status.py se realmente evitano ripetizioni; Python stdlib, read-only board, output READY/BLOCKED/violazioni con gate e permessi; non secondo stato autorevole). build.ps1/test.ps1/smoke.ps1 al task pertinente quando esistono build/test/servizi. No runtime Python obbligatorio, nessun progetto infrastrutturale separato. Script con exit code reale, dry run per mutazioni, file ignorati per log privati. Non creare tutti gli script per principio.
Hook nativi opzionali .codex/hooks.json: verificare schema/eventi supportati e trust nel client, usare solo script deterministici non LLM. SessionStart summary breve, SubagentStart metadata, SubagentStop verifica handoff, PreCompact checkpoint, PostCompact puntatori, Stop/Interrupt registrazione se disponibili. Hook non scrivono board concorrente, non falsificano handoff o evidenze, niente loop di continuazione, network o comandi distruttivi; non affidarsi a hook per garanzia handoff (manuale/rescue sempre obbligatorio). Test leggero idempotenza e stop; se non supportato/overhead eccessivo, rinviare, non bloccare sviluppo. Non alterare trust globale.
Metriche per task/sessione, se realmente disponibili: input/cached/output/reasoning, crediti, deleghe, compattazioni, completamenti e rework. Non inventare stime né trattare output cap come budget credito; informative, non vincolanti. Nessun benchmark aggiuntivo obbligatorio.
