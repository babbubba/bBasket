# T01 — Inventario toolchain Windows e indicatori input

Data: 2026-11-29 (Europe/Rome)
Branch: `codex/m0-preflight`; HEAD iniziale `78b055a94d9c455bac432f5f9bc8abdebba61e74`.

## Esiti

| Componente | Esito osservato | Stato |
|---|---|---|
| PowerShell | 7.6.9 | Disponibile |
| Python | 3.13.17 | Disponibile |
| Git | 2.56.0.windows.4 | Disponibile |
| GitHub CLI | 2.103.3 | Disponibile; autenticazione non verificata |
| ripgrep | 15.2.0, PCRE2 disponibile | Disponibile |
| Docker CLI | 29.9.2 | Disponibile |
| Docker Engine | Server 29.9.2, `docker info` riuscito | Raggiungibile |
| .NET SDK | 10.0.403; un SDK elencato | Disponibile |
| Node.js / npm | 26.13.0 / 11.20.0 | Disponibili |
| ADB | comando non risolto (`adb` non riconosciuto) | Assente dal PATH; nessun device interrogabile |
| Android/JAVA env | nessuna variabile con nome corrispondente presente | Non configurato via env |
| Playwright CLI | comando non risolto | Non disponibile come comando; dipendenza locale non verificata |
| Dipendenze npm locali | `node_modules` assente; nessun `package.json` o lockfile npm in root | Non installate/non rilevate in root |

## Indicatori input Sparky

Controllati soltanto nomi di variabili d’ambiente (senza valori), nomi di file di configurazione/progetto in root (senza contenuti) e nomi `*.env`, `*sparky*`, `*llama*`, `*endpoint*`, `appsettings*.json` visibili a ripgrep. Nessun nome di variabile corrispondente e nessun file corrispondente rilevato. Non sono stati letti segreti, endpoint, seriali o percorsi personali. Questo non dimostra l’assenza di configurazione esterna al worktree e non verifica l’accesso/reachability Sparky.

## Comandi e risultati

Comandi eseguiti nel worktree indicato; exit code riportati dal processo, non dal contenuto testuale.

| Comando / prova | Exit | Risultato |
|---|---:|---|
| `$PSVersionTable.PSVersion.ToString()` | 0 | 7.6.9 |
| `python --version` | 0 | Python 3.13.17 |
| `gh --version` | 0 | 2.103.3 |
| `rg --version` | 0 | 15.2.0 |
| `git --version` | 0 | 2.56.0.windows.4 |
| `docker --version` | 0 | 29.9.2 |
| `docker info --format '{{.ServerVersion}}'` | 0 | 29.9.2 |
| `dotnet --list-sdks` | 0 | 10.0.403 |
| `node --version; npm --version` | 0 | v26.13.0; 11.20.0 |
| `adb version` | 1 | comando non riconosciuto |
| `adb devices` con output seriali escluso e riepilogo stati | n/a | non eseguito: `adb` assente |
| Ricerca sola presenza nomi env Sparky/LLAMA/OpenAI/endpoint | 0 | nessun nome trovato |
| Ricerca nomi file config Sparky/LLAMA/endpoint/env/appsettings nel worktree | 0 | zero file trovati |
| `Test-Path node_modules`, `package.json`, `package-lock.json` | 0 | tutti assenti in root |
| `Get-Command` disponibilità CLI (inclusi adb/Playwright) | 1 | CLI base risolte; adb e Playwright non risolti |

Le righe di ricerca sono state limitate ai nomi e agli stati. Nessuna prova di autenticazione gh, device Android, servizio remoto, modello o protocollo è stata eseguita. Le prove T02/T03 restano ai rispettivi task. Nessun test di prodotto richiesto/eseguito.

## Limiti e prossime azioni

- Coordinatore: bootstrap Codex/config locale, verifica client/modelli/effort/multi-agent e decisione fallback Android secondo task packet; nessuna modifica globale.
- T02: determinare input/autorizzazione e accesso Sparky tramite canale approvato; questa ricognizione non fornisce credenziali né prova connettività.
- T03: installare/individuare ADB solo nel perimetro autorizzato e provare APK/device/HTTPS/auth. Al momento nessun ADB o device è disponibile via PATH.
- Nessun gate è valutato o passato da questo inventario.
