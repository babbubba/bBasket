# Evidenza: drill key ring (chiave provider salvata dal pannello) su restart, Update, Backup/Restore (OR09)

Data 2026-12-02. Branch `feature/or-keyring-drill` (base 97fc842). Ambiente: Windows 11, Docker Compose, PowerShell 7, stack **isolato** `bbasket-orkr` (porta 58631, subnet edge 172.30.63.0/24, `Ai__Mode=Fake` + `Ai__OpenRouter__Enabled=true`, dati sintetici). Immagini costruite da questo worktree con gli stessi Dockerfile del release (`docker build -t ghcr.io/babbubba/bbasket-api:0.1.0-preview.orkr1 .` exit 0; `docker build -f deploy/local/Web.Dockerfile -t ...bbasket-web:0.1.0-preview.orkr1 .` exit 0); `orkr2` e' un retag delle stesse immagini (Update verso tag diverso, `-SkipPull`). Bundle = copia di `deploy/release` del worktree. Nessuna chiamata a OpenRouter/Sparky o ad altri host (il test connessione non e' stato eseguito); chiave fittizia `sk-or-v1-` + 64 hex casuali generata a ogni run e mai salvata; account sintetico `admin@orkr.test` con AiConfigurationAdmin. Container `bbasket-orui-*` e `bbasket-personal-*` non toccati (in questa macchina `personal` non era in esecuzione).

## Risultati

| # | Passo / comando (sintesi) | Exit | Risultato |
|---|---|---|---|
| 1 | `Install-BBasket.ps1 -Version 0.1.0-preview.orkr1 -SkipPull -ProjectName bbasket-orkr ...` (prima prova: la cartella privata pre-creata vuota e' stata rifiutata come incompleta, rifatta da zero) | 0 | login page 200, ready 200 |
| 2 | `New-BBasketAccount.ps1 -AccountFile ...` (prima password rifiutata dalla policy Identity, seconda ok) | 0 | AiConfigurationAdmin, CatalogCurator |
| 3 | login API + PUT `/admin/ai/providers/openrouter/settings` (`apiKeyAction=replace`, URL predefinito, enabled) | 200 | GET: `state=configured`, `source=database`, `apiKeySource=database`, `hasApiKey=true`, `apiKeyUnreadable=false`, `Cache-Control: private, no-store`, version 1 |
| 4 | PUT `/providers/sparky/settings` (URL sintetico, `remove`) | 409 | `provider_not_applicable`: con `Ai__Mode=Fake` Sparky non e' modificabile (contratto: applicabile solo con `Ai:Mode=Sparky`). Passo non eseguibile in questa configurazione; il caso Sparky resta coperto dai test automatici. Non e' un difetto |
| 5 | `Stop-BBasket.ps1` poi `Start-BBasket.ps1` | 0 / 0 | GET identico (`hasApiKey=true`, `apiKeyUnreadable=false`, version 1); log API: nessuna eccezione crittografica, solo info Data Protection |
| 6 | `docker tag` orkr1->orkr2, `Update-BBasket.ps1 -Version 0.1.0-preview.orkr2 -SkipPull` | 0 | backup pre-update verificato, migrazione ok, `Updated ... (login page 200, ready 200)`; GET identico |
| 7 | `Backup-BBasket.ps1` | 0 | "19 files, EF migrations applied: 20"; contiene `data-protection.tar.gz` (1 file chiave XML) e in `private/` `data-protection.pfx` e `data-protection-password` |
| 8 | `docker compose down --volumes` (stack distrutto) poi `Restore-BBasket.ps1 -BackupPath ... -SkipPull -Confirm -SkipSafetyBackup` direttamente | 1 | `Docker volume 'receipt-storage' ... was not found`: il restore richiede volumi esistenti (sostituisce il contenuto). Non e' perdita di key ring: vedi nota sotto |
| 9 | `down --volumes`, `Install-BBasket.ps1` sulla **stessa cartella privata** (crea volumi/migrazioni vuoti), poi `Restore-BBasket.ps1 ... -Confirm -SkipSafetyBackup` | 0 / 0 | `Restore complete ... ready`; il volume `data-protection` contiene di nuovo la chiave originale (stesso id `key-e7a15283...`, sostituisce quella creata dall'install); login 204; GET identico: `hasApiKey=true`, `apiKeyUnreadable=false`, `source=database` |
| 10 | Controllo negativo: stop api/web, svuotati i file del solo volume `data-protection`, `Start-BBasket.ps1` | 0 | API **avviata** (ready 200, login 204); GET: `state=notConfigured`, `hasApiKey=false`, `apiKeyUnreadable=true`, `source=database`, nessun fallback alla chiave del deploy; log API `warn ... AiProviderSettings: The stored API key of provider OpenRouter cannot be decrypted with the current key ring; it must be entered again.` Il volume ha generato un nuovo anello (1 chiave nuova) |
| 11 | scansione dei log compose per `sk-or-v1` | 0 | 0 occorrenze (la chiave non compare nei log) |

Nota (passo 8-9): `Restore-BBasket.ps1` non ricrea i volumi e non riporta indietro la cartella privata (voluto). Dopo un `down --volumes` o su un host nuovo si deve prima eseguire `Install-BBasket.ps1` **con la cartella privata originale** (PFX e password), poi il Restore. Con una cartella privata nuova il PFX non sarebbe quello che protegge le chiavi del backup e la chiave salvata risulterebbe illeggibile (stesso esito del passo 10: errore esplicito e re-inserimento). Il runbook gia' elenca la cartella privata come parte del backup; non e' stato modificato alcuno script.

## Pulizia e verifica

`Stop-BBasket.ps1 -Down`, `docker volume rm` dei 3 volumi del progetto, `docker rmi` dei tag `...orkr1/orkr2` (api e web), `docker rmi alpine:latest` (immagine di servizio scaricata per ispezionare il volume, assente prima). Verifica: `docker ps -a`, `docker volume ls`, `docker network ls`, `docker images` filtrati su `orkr` non restituiscono nulla; container `bbasket-orui-*` ancora Up. File di lavoro (account, log, backup con segreti sintetici) fuori dal repository, nella cartella temporanea della sessione.

## Difetti e limiti

- Nessun difetto negli script di backup/restore: il key ring (volume e PFX) e' incluso e ripristinato; nessuna modifica a script o compose.
- Non provato: ramo Sparky/llama.cpp con URL (richiede `Ai__Mode=Sparky`), PFX sostituito con anello presente (stesso effetto del passo 10 per costruzione), scansione del dump DB per la chiave in chiaro (coperto da test automatici di cifratura), upgrade `-Profile Vps`.
