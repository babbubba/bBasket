# Evidenza: drill di aggiornamento in-place 743eaf5 -> d39764a (epic OR)

Data 2026-12-02. Branch `feature/or-upgrade` (base `dev` d39764a). Ambiente: Windows 11, Docker Compose 5.6.1, PowerShell 7, stack **isolato** `bbasket-orupg` (porta 58621, subnet edge 172.30.62.0/24, AI Fake, dati sintetici). L'installazione personale `bbasket-personal-*` non è stata fermata, aggiornata né scritta (solo `docker ps`/`docker inspect` in lettura; dopo il drill i tre container risultano ancora Up con le stesse immagini).

## Versione dell'ambiente personale (rilevata da label/immagini)

| Servizio | Immagine | Note |
|---|---|---|
| api | `ghcr.io/babbubba/bbasket-api:0.1.0-preview.743eaf5` | revision 743eaf5, antenata di d39764a |
| web | `ghcr.io/babbubba/bbasket-web:0.1.0-preview.2229267` | avviata con un file compose di override esterno al bundle |
| postgres | `postgres:18.7` (digest fissato) | progetto `bbasket-personal`, origin <host LAN privato>, edge 172.30.61.0/24 |

Il drill usa 743eaf5 (bundle `deploy/release` estratto con `git archive 743eaf5`, immagini locali `...743eaf5`) come versione di partenza, equivalente a livello schema/API; `2229267` differisce solo nel frontend.

## Migrazioni nuove (743eaf5 -> d39764a)

`git diff --name-only 743eaf5 HEAD` su `Persistence/Migrations`: unica migrazione nuova `20261202042759_OrAiUsageLedger` (+ snapshot). Contenuto: `CREATE TABLE processing.ai_usage_budget`, `processing.ai_usage_calls`, 5 indici; `Down` solo `DROP TABLE` delle due tabelle nuove. Nessun `ALTER/DROP/UPDATE/DELETE` su tabelle esistenti: additiva e non distruttiva. Script idempotente generato con `dotnet ef migrations script 20261201212559_X3ResolutionJobs --idempotent` (SDK nel container, exit 0, 103 righe): ogni blocco è protetto da `IF NOT EXISTS(SELECT 1 FROM public.__ef_migrations_history WHERE "MigrationId" = '20261202042759_OrAiUsageLedger')`. Nota: l'aggiornamento reale usa `api --migrate` (EF `Migrate`, basato sulla cronologia), non lo script SQL.

Cambi release in d39764a: `compose.yaml` aggiunge il secret opzionale `openrouter_api_key` (file `<privata>/openrouter-api-key`); `Get-InstalledContext` (Common) e `Install-BBasket.ps1` creano il file vuoto se manca.

## Procedura e risultati

Immagini d39764a costruite dal worktree (stesso Dockerfile del release workflow): `docker build -t ghcr.io/babbubba/bbasket-api:0.1.0-preview.d39764a .` (exit 0) e `docker build -f deploy/local/Web.Dockerfile -t ghcr.io/babbubba/bbasket-web:0.1.0-preview.d39764a .` (exit 0). Dopo l'ultimo punto restano nel Docker locale (servono per l'aggiornamento reale con `-SkipPull`).

| # | Comando (sintesi) | Exit | Risultato |
|---|---|---|---|
| 1 | bundle 743eaf5 `./Install-BBasket.ps1 -Version 0.1.0-preview.743eaf5 -SkipPull -ProjectName bbasket-orupg -HttpsPort 58621 -EdgeSubnet 172.30.62.0/24 -ProxyIp 172.30.62.10 -AiEnvFile <sentinella> -AiKeyFile <sentinella>` | 0 | login 200, ready 200; 17 migrazioni; **nessun** `openrouter-api-key` (come l'install personale) |
| 2 | bundle 743eaf5 `./New-BBasketAccount.ps1 -AccountFile ...` x3 (curator, owner, keeper) | 0 | 3 account con capability AiConfigurationAdmin/CatalogCurator |
| 3 | `node tests/smoke/restore-drill.mjs seed ...` | 0 | catena/negozio/prodotto/formato, 2 scontrini confermati, originale PNG sintetico in storage (sha 4caa77d5...), revoca autorizzazione prezzo (1 fonte pending, 1 pubblicata, 1 osservazione di mercato) |
| 4 | PUT `/admin/ai/specialists/ProductResolver` e `MerchandiseClassifier` -> `fake-text-v1` | 200 | versione config AI = 2 |
| 5 | snapshot pre-update (`04-snapshot-before`): conteggio righe di 75 tabelle, SHA-256 dei file privati, volumi e contenuto, migrazioni | - | baseline |
| 6 | **bundle d39764a** `./Update-BBasket.ps1 -Version 0.1.0-preview.d39764a -SkipPull -ProjectName bbasket-orupg -PrivateDirectory <priv>` | **0** | backup verificato (v743eaf5), migrazione ok, `Updated to 0.1.0-preview.d39764a (login page 200, ready 200)` |
| 7 | snapshot post-update vs baseline | - | uniche differenze: `__ef_migrations_history` 17->18 (`OrAiUsageLedger`), `ai_usage_budget`/`ai_usage_calls` create (0 righe), +1 job/trigger Quartz (job OR), nuovo file `openrouter-api-key` (0 byte). Tutte le altre 70 tabelle con righe identiche; SHA-256 di tutti i 12 file privati (segreti, pfx, certificati, ai.env, ai-api-key) identici; data di creazione dei 3 volumi invariata; contenuto `receipt-storage` (2 blob) e `data-protection` (key ring) identico |
| 8 | `restore-drill.mjs verify` | 0 | PASS: cookie di sessione emesso prima dell'update ancora valido (key ring), autorizzazioni prezzo/fonti invariate, mercato invariato, byte dell'originale identici, isolamento tra workspace |
| 9 | GET `/admin/ai/specialists` | 200 | identico al prima (versione 2, stesse selezioni e `contractVersion`); `/admin/ai/providers` (Fake attivo, Sparky/OpenRouter off), `/admin/ai/usage/summary` e `/usage/budget` 200 sulla nuova versione |
| 10 | scrittura `openrouter-api-key` sentinella + selezione AI (versione 3); `Update-BBasket.ps1 -Version 0.1.0-preview.failtest -SkipPull` con immagine `failtest` volutamente non migrabile (tag locale dell'immagine web come api) | **1** | `Update failed: docker compose run --rm migrate failed with exit code 2` -> rollback automatico dal backup pre-update -> `Rolled back: version 0.1.0-preview.d39764a is ready (login 200, ready 200)` |
| 11 | snapshot pre/post fail-test + `verify` + config AI | 0 | nessuna differenza (nemmeno il file sentinella `openrouter-api-key`, non sovrascritto); verify PASS; config AI versione 3 |
| 12 | **rollback manuale a pre-OR**: bundle d39764a `./Restore-BBasket.ps1 -BackupPath <backup v743eaf5> -SkipPull -Confirm -ProjectName bbasket-orupg -PrivateDirectory <priv>` | **0** | backup di sicurezza dello stato d39764a, restore db+volumi, immagini 743eaf5 (`docker ps` conferma api/web `...743eaf5`), `Restore complete ... ready` |
| 13 | snapshot post-rollback vs baseline pre-update | - | identico (17 migrazioni, tabelle OR assenti, conteggi, hash file e volumi) salvo `openrouter-api-key` (segreto corrente, non rimosso: atteso) e un contatore Quartz runtime; `verify` PASS; config AI versione 2 con le selezioni originali |
| 14 | secondo `Update-BBasket.ps1 -Version 0.1.0-preview.d39764a -SkipPull` dopo il rollback | 0 | riapplica la migrazione, 18 migrazioni; riaggiornamento dopo rollback sicuro |
| 15 | `Update-BBasket.ps1 -Version 0.1.0-preview.doesnotexist` (senza `-SkipPull`) | 1 | `Update aborted before any change: docker compose pull ... failed. Version ... keeps running`; stack invariato e `BBASKET_VERSION` ripristinato |

## Pulizia

`Stop-BBasket.ps1 -Down` + `docker volume rm` dei 3 volumi con label `com.docker.compose.project=bbasket-orupg`, rimozione dei tag locali `...failtest`. Verifica: `docker ps -a`, `docker volume ls`, `docker network ls` filtrati su `orupg` non restituiscono nulla. Container `bbasket-personal-*` Up con le immagini di partenza. Restano intenzionalmente le immagini `ghcr.io/babbubba/bbasket-{api,web}:0.1.0-preview.d39764a`. File di lavoro (log, account sintetici, backup del drill) fuori dal repository, nella scratchpad della sessione.

## Difetti e limiti

- Nessun difetto negli script: Update/Backup/Restore/Common non sono stati modificati. Aggiunti solo documentazione (runbook, riga nel README, questa evidenza).
- Messaggio `libgssapi_krb5.so.2 ... cannot open shared object file` durante `--migrate`: probe Kerberos di Npgsql, non bloccante (documentato nel runbook).
- Rollback: i dati creati dopo il backup si perdono (recuperabili solo dal backup di sicurezza); la cartella privata non viene riportata indietro (voluto).
- Non provato: personal reale (vincolo), AI Sparky/OpenRouter live (OR08 resta bloccato), upgrade con `-Profile Vps`, web 2229267 -> d39764a in senso stretto (stesso schema/API di 743eaf5 lato backend).
- Rischio per l'install personale: i container sono stati avviati a mano con compose diversi dal bundle (file di override del web fuori repository). Prima di `Update-BBasket.ps1` verificare in `bbasket.env` che non ci sia `BBASKET_COMPOSE_OVERRIDES` che fissa le immagini (runbook, pre-check 2).
