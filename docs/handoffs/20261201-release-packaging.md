# Handoff 20261201 / release-packaging / subagent

- Timestamp UTC: 2026-12-01
- Parent session ID / task packet path: coordinator prompt "release packaging v0.1.0-beta.1" (no packet file)
- Handoff file destination and transfer to coordinator (source + canonical path): docs/handoffs/20261201-release-packaging.md on branch feature/release-0.1.0
- Active lock paths / claimed UTC: .github/workflows/release.yml, deploy/release/**, .gitattributes (one line), this handoff
- Autore/role: subagent
- Requested / actual model ID and effort: Unknown / claude-sonnet-5-5
- Escalation / delegation count: none / 0
- Usage metrics: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD: C:\source\repos\babbubba\bBasket-release, feature/release-0.1.0, 276b929 -> see commits on the branch
- Assigned task, R IDs, gate, owner: release packaging (no R ID, no gate)
- Stato proposto: REVIEW (local simulation PASS; GHCR publication and tag build NOT RUN)
- Handoff precedenti consultati: none
- Spec/ADR e versione consultate: AGENTS.md, docs/execution/WORKFLOW.md (Integrazione e pulizia Git), deploy/local/README.md

## Scope e risultato
Obiettivo: pacchetto di rilascio da immagini GHCR, senza nuove funzioni e senza toccare pipeline di estrazione/AI. Fatto: workflow `release.yml`, `deploy/release/` (compose image-only, override VPS, script PowerShell, README italiano). Non-scope: deploy reale, pubblicazione immagini, bash equivalenti (si documenta `pwsh` su Linux).
- Workflow tag `v*` + dispatch con tag: PASS in revisione statica; NOT RUN (serve il tag su GitHub). Azioni fissate per SHA (risolti con `gh api`).
- Compose image-only con `BBASKET_VERSION` obbligatoria, `config --quiet`: PASS (default e VPS); senza versione fallisce con messaggio: PASS.
- Install/Account/Backup/Update/Rollback/Restore/Status/Start/Stop/Logs: PASS su progetto isolato `bbasket-reltest` (vedi tabella).

Decisioni: Update esegue il pull PRIMA del backup (un tag inesistente non ferma né modifica nulla) e poi backup con app ferma, migrazione, avvio, smoke, rollback automatico (restore DB + volumi dal backup) su errore dopo il backup. Il backup salva anche la chiave della CA privata (`tls-root-private-key.pem`) per rinnovare il certificato server (397 giorni) senza ri-installare la CA sui telefoni. L'api non ha healthcheck: l'immagine runtime non ha curl; la readiness è coperta dall'healthcheck del web su `/api/v1/ready`.

Manopole: presenti = log rotation, restart, limiti mem/CPU via env, pool Npgsql (nelle stringhe di connessione, `-DbPoolSize`, 10 nel profilo VPS), livello log EF (`BBASKET_EF_LOG_LEVEL`, default Warning). Differite = concorrenza Quartz (fissa a 1 in `ProcessingRegistration.cs`, nessuna chiave di configurazione), arm64, bash equivalenti, certificato pubblico/ACME sul VPS.

## Modifiche
- `.github/workflows/release.yml`; `deploy/release/{compose.yaml,vps.compose.yaml,init-postgres.sh,BBasket.Common.ps1,Install-BBasket.ps1,New-BBasketAccount.ps1,Start-BBasket.ps1,Stop-BBasket.ps1,Get-BBasketStatus.ps1,Show-BBasketLogs.ps1,Backup-BBasket.ps1,Update-BBasket.ps1,Restore-BBasket.ps1,README.md}`; `.gitattributes` (+ `deploy/release/*.sh text eol=lf`).
- `init-postgres.sh` è copia identica di `deploy/local/init-postgres.sh` (il bundle contiene solo deploy/release); da tenere allineata.
- Nessun contratto API/schema modificato; nessun segreto nel diff (gitleaks CI-pinned: no leaks).

## Test ed evidenze
Immagini locali `ghcr.io/babbubba/bbasket-{api,web}:0.1.0-beta.1-local` costruite con gli stessi Dockerfile del compose. Progetto `bbasket-reltest`, porta 58490, subnet 172.30.70.0/24, cartella privata sotto `...\bBasket\private\reltest-20261201` (rimossa).

| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| `Install-BBasket.ps1 -Version 0.1.0-beta.1-local -SkipPull ...` | Docker 29.9.2, Compose 5.6.1, pwsh 7 | 0 | PASS | stack sano, login 200, ready 200 |
| `Install-BBasket.ps1` rieseguito | idem | 0 | PASS | segreti invariati (hash uguale) |
| `Install-BBasket.ps1 -RenewTls -TlsName ...` | idem | 0 | PASS | nuova leaf, stessa CA, `openssl verify` OK, SAN corretto, TLS servito con CA: Verification OK |
| `New-BBasketAccount.ps1 -AccountFile ... -RemoveSource` | idem | 0 | PASS | "Account provisioned", capability AiConfigurationAdmin+CatalogCurator, JSON temporaneo e sorgente rimossi |
| `Get-BBasketStatus.ps1` | idem | 0 | PASS | HEALTHY, versioni da file e label |
| `Backup-BBasket.ps1` | idem | 0 | PASS | manifest con 18 file, SHA-256 verificati, 16 migrazioni EF |
| `Update-BBasket.ps1 -Version ...-local2 -SkipPull` (stessa immagine) | idem | 0 | PASS | backup, migrate, up, smoke 200/200 |
| `Update-BBasket.ps1 -Version ...-nonexistent` | idem | 1 | PASS | pull negato, nessuna modifica, versione precedente resta attiva |
| `Update-BBasket.ps1 -Version ...-bad` (migrate ok, api esce con 1) | idem | 1 | PASS | rollback automatico: restore DB+volumi, versione precedente sana (login 200, ready 200) |
| `Restore-BBasket.ps1 -BackupPath <b> -Confirm` dopo secondo account | idem | 0 | PASS | utenti 2 -> 1, versione del backup ripristinata, safety backup creato; senza `-Confirm` rifiuta |
| `Stop`/`Start`/`Show-BBasketLogs` | idem | 0 | PASS | volumi intatti, rilancio ok |
| `docker compose -f compose.yaml -f vps.compose.yaml config --quiet` | Compose 5.6.1 | 0 | PASS | con BBASKET_VERSION e BBASKET_PRIVATE_DIR impostate |
| Teardown solo `bbasket-reltest` (container, rete, 3 volumi, cartella privata e backup) | idem | 0 | PASS | progetti bbasket-local, nutrition-live, t18-live non toccati |

Non eseguiti: build/push reale su GHCR e upload alla Release (richiede un tag), prova del profilo VPS su Linux (solo `config`), test su telefono Android reale (T03/T35 bloccati su dispositivo), qualsiasi pull da GHCR. Live vs fake: provider AI Fake, nessuna chiamata a Sparky.

## Blocchi/rischi
- Le immagini GHCR nascono private: rendere pubblici i package `bbasket-api` e `bbasket-web` (o fare `docker login ghcr.io` sull'host) e collegare i package al repo (label `org.opencontainers.image.source` già impostata).
- Il workflow non esegue i test: va taggato un commit già verde su CI di `dev`. Il bundle viene caricato sulla Release solo se esiste (creare prima la Release o rilanciare il job via dispatch).
- Il log EF dell'API è molto verboso a livello Information: nel compose release è portato a Warning.
- Profilo VPS non provato su Linux/2 vCPU; i limiti sono stime iniziali.
- File fuori ownership non toccati (T34 backup di deploy/local, RUNBOOK, T33).

## Ripresa
Prossimo passo: coordinatore integra su dev, crea tag `v0.1.0-beta.1` e Release, verifica il run di `release.yml`, imposta la visibilità dei package, poi prova `Install-BBasket.ps1 -Version 0.1.0-beta.1` da bundle scaricato. Da non rifare: simulazione locale install/update/rollback/restore (già PASS). Checklist: diff reviewed, tests recorded, secrets excluded, handoff persisted, coordinator notified.
