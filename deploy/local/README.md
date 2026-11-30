# Stack di sviluppo locale

Eseguire dalla radice con Docker Compose e PowerShell 7. Lo stack serve la PWA e l'API dallo stesso origin HTTPS. Solo nginx pubblica la porta, su loopback. PostgreSQL rimane su una rete interna. Il ruolo di migrazione crea lo schema prima dell'avvio del runtime, che ha accesso ai dati senza permessi DDL. Quartz usa un unico scheduler e lo stage stub M1.

## Avvio e primo accesso

```powershell
./deploy/local/Initialize-LocalDev.ps1
docker compose config --quiet
docker compose build
docker compose up -d --no-build --wait
```

Lo script crea `.local-dev` con password distinte, certificato HTTPS di localhost e certificato di cifratura Data Protection. Conservare la cartella in uno spazio accessibile solo al proprio utente. Per tenerla fuori dal worktree, passare `-PrivateDirectory` con una nuova cartella privata e impostare `BBASKET_PRIVATE_DIR` allo stesso percorso prima dei comandi Docker. L'override `BBASKET_HTTPS_PORT` cambia porta pubblicata e origin Identity insieme. In caso di conflitto della rete bridge, impostare esplicitamente `BBASKET_EDGE_SUBNET` e `BBASKET_PROXY_IP` con un IP appartenente alla nuova sottorete.

```powershell
docker compose exec -T web curl --fail --cacert /run/secrets/tls_root_certificate https://localhost:8443/api/v1/ready
```

Per aprire la PWA su `https://localhost:8443`, importare solo `tls-root.pem` nell'archivio di autorità attendibili del browser o dell'utente locale. Conservare il fingerprint per rimuovere quella CA a fine esercizio. Il file PEM è pubblico. La chiave TLS, il certificato PFX di Data Protection e le password restano privati. Il certificato locale scade dopo 90 giorni. Usare sempre verifica TLS.

Predisporre fuori Git un JSON temporaneo con `email`, `password`, `workspaceId` (UUID) e `workspaceName`. Usare un account locale con password conforme a Identity. Il comando amministrativo crea un account, senza aggiornare un'identità esistente.

```powershell
$accountFile = (Resolve-Path '<file-privato-account.json>').Path
docker compose run --rm --no-deps -v "${accountFile}:/run/account.json:ro" api --provision-account /run/account.json
```

Rimuovere il JSON quando non serve più. Aprire la PWA ed effettuare login e logout. Hostname, origin e fiducia TLS dello stack predefinito sono per il loopback. L'accesso futuro da smartphone richiede un opt-in su interfaccia o gateway privato autorizzato, un hostname con certificato attendibile dal telefono e lo stesso origin in `Auth__PublicOrigin`. Proteggere il routing con la rete privata prevista e mantenere PostgreSQL e API non pubblicati.

## Stop, aggiornamenti e ripristino

`docker compose down` ferma lo stack conservando i volumi PostgreSQL, originali e key ring cifrato. Conservare matching certificato e password Data Protection. Prima di aggiornare o migrare dati da conservare, fermare web e API, eseguire un dump PostgreSQL e acquisire copie coerenti dei volumi file e dei materiali privati nello stesso punto temporale. Per tornare indietro ripristinare quel set in un progetto Compose separato e validare readiness, accesso e originali prima del passaggio. Il ripristino completo con dati applicativi è una prova separata di rilascio. I file di inizializzazione Postgres si applicano alla creazione del volume; per rotare password di un DB esistente, modificare i ruoli e aggiornare insieme i file dei segreti.

`./tests/smoke/Invoke-ComposeSmoke.ps1` crea un progetto e credenziali sintetiche propri. Verifica HTTPS, Identity, isolamento A/B, migrazioni e il flusso da upload autenticato a revisione della bozza dopo l'estrazione via Quartz. Usa Node 26.13.0 e il provider fake fissato nella configurazione dello smoke. Al termine rimuove le risorse temporanee.
