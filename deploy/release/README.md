# bBasket - installazione da immagini (v0.1.0-beta.3)

Questo bundle installa bBasket senza codice sorgente, solo da immagini container pubblicate su GHCR:

- `ghcr.io/babbubba/bbasket-api:<versione>` (API, migrazioni, Quartz)
- `ghcr.io/babbubba/bbasket-web:<versione>` (PWA + nginx HTTPS, unico servizio esposto)
- PostgreSQL 18 (immagine ufficiale, fissata per digest) su rete interna, senza porte sull'host

Il riferimento è sempre una versione esatta (`BBASKET_VERSION`), mai `latest`. Gli script sono PowerShell 7 (`pwsh`), su Windows e su Linux. Prerequisiti: Docker con Compose 2.24 o successivo e PowerShell 7.

> Il bundle contiene solo script e compose, senza segreti. I segreti vengono generati in una **cartella privata** fuori dal bundle (`-PrivateDirectory`) e non vanno mai committati né copiati in chat.

## 1. Installazione

Scaricare `bbasket-deploy-<versione>.zip` dalla GitHub Release, verificare l'hash (`.sha256`), estrarlo in una cartella stabile ed eseguire da lì:

```powershell
# Solo questo PC (HTTPS su loopback)
./Install-BBasket.ps1 -Version 0.1.0-beta.3

# PC + smartphone sulla rete di casa: bind su un solo IP privato dell'host
./Install-BBasket.ps1 -Version 0.1.0-beta.3 -BindAddress <IP-LAN-host>
```

Lo script, in modo idempotente:

1. crea la cartella privata (default: `%LOCALAPPDATA%\bBasket\private\<progetto>` su Windows, `~/.local/share/bbasket/private/<progetto>` su Linux) **solo se non esiste**: password PostgreSQL distinte per ruolo owner/runtime, certificato Data Protection, CA privata e certificato server con SAN per `localhost` e per i nomi/IP richiesti. Se la cartella esiste i segreti **non** vengono rigenerati;
2. scrive `bbasket.env` (impostazioni non segrete) e `ai.env`/`ai-api-key` (vedi sotto);
3. scarica le immagini, avvia PostgreSQL, applica le migrazioni con il ruolo owner, avvia API e web (il runtime non ha permessi DDL);
4. attende `https://.../accedi` e `/api/v1/ready` e salva la versione installata in `installed-version`.

Parametri utili: `-ProjectName`, `-PrivateDirectory`, `-HttpsPort` (default 8443), `-TlsName <host-o-IP>` (ripetibile), `-PublicOrigin`, `-EdgeSubnet`/`-ProxyIp` (default `172.30.60.0/24` e `.10`; lo script rifiuta sottoreti che si sovrappongono a reti Docker esistenti), `-Profile Vps`, `-DbPoolSize`, `-ComposeOverride <file>`, `-SkipPull` (immagini già presenti, per prove locali), `-Registry`.

Origin e certificato devono coincidere con l'indirizzo con cui si apre la PWA: Identity usa cookie sicuri legati all'origin. Per cambiare indirizzo, rieseguire `Install-BBasket.ps1 -RenewTls -BindAddress <nuovo-IP>` (emette un nuovo certificato dalla stessa CA già installata sui dispositivi).

### Configurazione AI (privata)

Per default `ai.env` contiene `Ai__Mode=Fake` (provider di prova integrato, solo per valutare l'interfaccia). Per usare un endpoint privato OpenAI-compatibile (Sparky) preparare fuori da Git un file di variabili con `Ai__Mode=Sparky`, `Ai__Sparky__BaseUrl`, ecc. e, se l'endpoint la richiede, un file con la sola chiave su una riga (llama.cpp senza autenticazione funziona senza chiave: nessun header `Authorization`):

```powershell
./Install-BBasket.ps1 -Version 0.1.0-beta.3 -AiEnvFile <sparky.env> -AiKeyFile <sparky-api-key>
```

I file vengono copiati nella cartella privata. L'endpoint e la chiave non entrano mai in immagini, compose o log. Le immagini non includono alcun runtime LLM. La scelta del modello per specialista avviene dal pannello admin AI (account con `AiConfigurationAdmin`). Dallo stesso pannello (ADR-34) si possono modificare URL, abilitazione e chiave di Sparky/llama.cpp e di OpenRouter; vedi sotto.

### OpenRouter (cloud, opzionale)

> **Funzionalità SPERIMENTALE:** integrazione OpenRouter non ancora collaudata con chiamate reali (gate OR-G2/OR-G3/OR-G4 aperti). Usarla solo con chiave dedicata con limite di spesa impostato su OpenRouter.

OpenRouter è un secondo provider, **spento di default**: senza configurazione l'installazione si comporta esattamente come prima. Per usarlo:

1. mettere la sola chiave (una riga, dedicata a bBasket) nel file `openrouter-api-key` della cartella privata (installer, update e start ne creano uno vuoto se manca, quindi le installazioni esistenti non vanno reinstallate; `BBASKET_OPENROUTER_KEY_FILE` indica un percorso alternativo);
2. aggiungere a `ai.env` la riga `Ai__OpenRouter__Enabled=true` e riavviare l'API. Per un'installazione solo cloud usare invece `Ai__Mode=OpenRouter` (Sparky non è richiesto); con `Ai__Mode=Sparky` + `Ai__OpenRouter__Enabled=true` entrambi i provider sono disponibili;
3. dal pannello admin AI scegliere provider e modello per ciascuno dei cinque specialisti.

#### URL, abilitazione e chiave dal pannello admin (ADR-34)

URL, abilitazione e chiave di OpenRouter e llama.cpp si possono configurare anche dal pannello admin AI → Provider (ADR-34), con precedenza sul deploy. Per ciascun provider il pannello (`/api/v1/admin/ai/providers/{OpenRouter|Sparky}/settings`) può impostare URL, abilitazione e chiave senza riavviare. **Precedenza per ogni valore**: impostazione salvata dal pannello (database), altrimenti `ai.env`/file chiave del deploy, altrimenti default (OpenRouter spento su `https://openrouter.ai/api/v1`). «Ripristina deploy» (`DELETE`) elimina l'override del provider e fa tornare i valori del deploy. La chiave si inserisce ma non si rilegge (write-only): è salvata cifrata nel database con ASP.NET Core Data Protection.

- **Il key ring deve restare quello dell'installazione.** Le chiavi salvate sono leggibili solo con il volume `data-protection` **e** il PFX con la sua password (cartella privata: `data-protection.pfx`, `data-protection-password`). Backup, ripristino e aggiornamento li conservano; se si perdono o si sostituisce il PFX, la chiave salvata risulta illeggibile (`apiKeyUnreadable`): reinserirla dal pannello oppure «Ripristina deploy». Mai usare `docker compose down --volumes`.
- **Host consentiti.** OpenRouter accetta solo `openrouter.ai`; per un proxy/gateway compatibile elencarne i nomi host nel deploy, ad esempio `Ai__OpenRouter__AllowedHosts=gateway.example.net` in `ai.env` (anche separati da virgola). Non sono mai ammessi indirizzi privati, loopback o link-local per il cloud. Per Sparky/llama.cpp si **raccomanda** di impostare `Ai__Sparky__AllowedHosts` con il solo host del proprio server (ad esempio `Ai__Sparky__AllowedHosts=sparky.lan`): senza elenco un amministratore AI può puntare il pannello a qualunque host della rete privata e la chiave verrebbe inviata lì. Dal pannello non sono mai ammessi `localhost` e gli indirizzi loopback (solo l'URL del deploy può usarli); `http` per Sparky è ammesso soltanto con `Ai__Sparky__AllowPrivateHttp=true`, come per l'URL del deploy. Senza elenco valgono comunque i controlli di rete privata e il path `/v1`. L'indirizzo è verificato al momento della connessione e i redirect non vengono seguiti, così la chiave va solo all'host approvato. Cambiare host dal pannello richiede di reinserire (o rimuovere) la chiave.
- **Senza chiave.** Con OpenRouter abilitato e nessuna chiave l'API **parte** e il provider risulta «non configurato» con errore esplicito; nessun fallback ad altri provider o modelli. Sparky senza `Ai__Sparky__BaseUrl` nel deploy parte e resta non configurato finché l'URL non è inserito dal pannello.
- **Effetto.** Dopo un salvataggio i job già accodati o in corso per quel provider falliscono con `provider_settings_changed` (stato di errore/retry esistente) e vanno rielaborati con le nuove impostazioni.
- **Test di connessione.** Gratuito (`GET /key` per OpenRouter, `GET /models` per llama.cpp), limitato a 6 al minuto per utente.

Il traffico verso OpenRouter parte solo per gli specialisti assegnati esplicitamente a OpenRouter, mai come fallback; le richieste impostano `require_parameters=true` e, di default (modalità protetta, ADR-35), `data_collection=deny` e `zdr=true`: alcuni modelli (anche gratuiti, ad esempio le varianti `:free`) possono quindi risultare non disponibili. L'amministratore AI può scegliere dal pannello (Provider → OpenRouter → «Conservazione dei dati») la modalità permissiva (`data_collection=allow`, `zdr=false`), con conferma esplicita: le foto degli scontrini possono allora essere conservate o usate dagli endpoint dei provider. Il deploy non può attivarla e un ripristino alle impostazioni del deploy torna alla modalità protetta; `allow_fallbacks=false` vale sempre. La chiave non è mai mostrata da UI, log o immagini (il pannello mostra solo se esiste e da dove proviene).
## 2. Primo account

Nessun account è creato in automatico. Con un JSON privato (`email`, `password`, `workspaceId`, `workspaceName`) oppure in modo interattivo:

```powershell
./New-BBasketAccount.ps1 -Email io@example.invalid -WorkspaceName "Casa"   # la password viene chiesta senza eco
./New-BBasketAccount.ps1 -AccountFile C:\privato\account.json -RemoveSource
```

Concede `AiConfigurationAdmin` e `CatalogCurator` (modificabile con `-Capabilities`). Il file temporaneo scritto per il comando viene sempre cancellato; il comando crea un account e non ne aggiorna uno esistente.

## 3. Uso quotidiano

```powershell
./Get-BBasketStatus.ps1        # servizi, health, versione installata e delle immagini, /api/v1/ready, scadenza TLS; exit 0 = sano
./Show-BBasketLogs.ps1 -Service api -Tail 100 [-Follow]
./Stop-BBasket.ps1             # ferma; -Down rimuove container e rete (mai i volumi)
./Start-BBasket.ps1
```

I servizi hanno `restart: unless-stopped`, quindi ripartono con Docker dopo un riavvio. I log usano `json-file` con rotazione (default 10 MB x 5 file, regolabile con `BBASKET_LOG_MAX_SIZE`/`BBASKET_LOG_MAX_FILE` in `bbasket.env`).

## 4. Backup e ripristino

```powershell
./Backup-BBasket.ps1                 # cartella <privata>/../backups-<progetto>/<progetto>-<UTC>-v<versione>
./Restore-BBasket.ps1 -BackupPath <cartella-backup> -Confirm
```

Il backup contiene: `db.dump` (`pg_dump` formato custom con `--create`), `receipt-storage.tar.gz` (originali), `data-protection.tar.gz` (key ring), `private/` (segreti, certificati, `bbasket.env`) e `manifest.json` con versione, immagini e SHA-256 di ogni file. Web e API vengono fermate durante la copia, quindi database e file sono allo stesso istante, poi riavviate (`-KeepStopped` le lascia ferme). **La cartella contiene segreti**: tenerla in un percorso accessibile solo al proprio utente e copiarla altrove (disco esterno, altro host). Senza `private/` e il key ring i dati cifrati non sono recuperabili.

`Restore-BBasket.ps1` verifica manifest e checksum prima di toccare qualcosa, esegue un backup di sicurezza dello stato corrente (`-SkipSafetyBackup` per saltarlo), sostituisce il **contenuto** di database e volumi file (i volumi Docker non vengono mai eliminati), imposta la versione del backup e attende la readiness. Se la cartella privata non esiste (nuovo host) viene ricreata dal backup. Senza `-Confirm` rifiuta di procedere. Provare periodicamente un ripristino su un progetto separato (`-ProjectName`, `-PrivateDirectory`, altra porta in `bbasket.env`).

## 5. Aggiornamento e rollback

```powershell
./Update-BBasket.ps1 -Version 0.1.0-beta.3
```

Sequenza: legge la versione installata, scarica le immagini target (se il tag non esiste non cambia nulla e la versione attuale resta attiva), esegue un backup consistente e tiene l'app ferma, applica le migrazioni con la versione target, avvia, verifica pagina di login e `/api/v1/ready` (HTTP 200). Se un passo dopo il backup fallisce, **rollback automatico**: ripristina database e file dal backup pre-aggiornamento, riavvia la versione precedente e la verifica. Exit code: 0 aggiornato, 1 fallito con rollback (o interrotto prima di modifiche), 2 rollback fallito (viene stampato il comando di ripristino manuale). Le migrazioni vanno solo in avanti: il ritorno a una versione precedente avviene sempre dal backup. Non avviare mai un'immagine precedente (per esempio `0.1.0-beta.2`) su un database già migrato né usare i `Down()` delle migrazioni EF, che servono solo ai drill: il codice precedente rivaluterebbe le fonti prezzo con regole vecchie (fonti parallele, `--migrate` interrotto).

Non esiste un riferimento `latest`: ogni aggiornamento indica la versione esatta. Con immagini già presenti nel Docker locale (non pubblicate su GHCR) aggiungere `-SkipPull`. Checklist operativa completa (pre-check, backup, update, verifica, rollback) per un'installazione esistente: [RUNBOOK-aggiornamento.md](RUNBOOK-aggiornamento.md).

## 6. PC e smartphone Android

1. Installazione con `-BindAddress <IP LAN dell'host>` (come sopra). Fissare l'IP dell'host nel router (DHCP riservato). Aprire la porta (default 8443) nel firewall dell'host **solo per la rete privata**. Non pubblicare mai la porta su Internet: l'app è pensata per rete privata o VPN, e la VPN non sostituisce l'autenticazione.
2. Sul PC: importare `tls-root.pem` (solo certificato pubblico) tra le autorità attendibili dell'utente, poi aprire l'origin (`https://<IP>:<porta>`).
3. Su Android: copiare **solo** `tls-root.pem` sul telefono (non la chiave). Impostazioni, Sicurezza e privacy, Altre impostazioni di sicurezza, Crittografia e credenziali, Installa un certificato, Certificato CA, scegliere il file. Verrà mostrato un avviso: è atteso per una CA personale. Rimuoverla da Credenziali attendibili a fine esercizio.
4. Aprire in Chrome `https://<IP>:<porta>`, effettuare il login e dal menu scegliere "Installa app" / "Aggiungi a schermata Home". La PWA si apre a schermo intero. Il certificato server dura 397 giorni: con `Get-BBasketStatus.ps1` si controlla la scadenza e con `Install-BBasket.ps1 -RenewTls -BindAddress <IP>` si rinnova senza reinstallare la CA sui dispositivi.

## 7. Profilo VPS Linux (2 vCPU / 4 GB condivisi)

```powershell
pwsh ./Install-BBasket.ps1 -Version 0.1.0-beta.3 -Profile Vps -TlsName bbasket.example.net -BindAddress 0.0.0.0 `
  -AiEnvFile /srv/bbasket-private/sparky.env -AiKeyFile /srv/bbasket-private/sparky-api-key
```

Aggiunge `vps.compose.yaml`: limiti memoria/CPU (API 1280 MB, PostgreSQL 1 GB, web 128 MB), PostgreSQL con `shared_buffers`/`max_connections` ridotti, pool Npgsql 10 connessioni sul ruolo runtime, log 5 MB x 3, GC workstation. Nessun runtime LLM: gli endpoint AI sono esterni e arrivano solo dai file privati. Un worker Quartz solo (valore già fisso nell'app). Tutti i limiti sono sostituibili con `BBASKET_*_MEM_LIMIT`, `BBASKET_*_CPUS`, `BBASKET_PG_*` in `bbasket.env`.

Linux: installare PowerShell 7 (`pwsh`) e usare gli stessi script. Servono un certificato accettato dai client: con una CA privata valgono le stesse istruzioni del telefono; l'uso di un certificato pubblico (reverse proxy esterno) richiede una modifica dell'edge non coperta da questa beta. Non esporre PostgreSQL né l'API: solo la porta HTTPS del servizio `web`.

## Riferimento impostazioni (`bbasket.env`)

| Variabile | Default | Note |
|---|---|---|
| `BBASKET_VERSION` | obbligatoria | versione esatta delle immagini, gestita da Install/Update |
| `BBASKET_PROJECT_NAME` | `bbasket` | prefisso di container, rete, volumi |
| `BBASKET_PRIVATE_DIR` | obbligatoria | cartella segreti |
| `BBASKET_HTTPS_BIND` / `BBASKET_HTTPS_PORT` | `127.0.0.1` / `8443` | indirizzo e porta pubblicati dal solo servizio web |
| `BBASKET_PUBLIC_ORIGIN` | `https://localhost:<porta>` | origin Identity |
| `BBASKET_EDGE_SUBNET` / `BBASKET_PROXY_IP` | `172.30.60.0/24` / `172.30.60.10` | rete edge; l'IP del proxy è l'unico fidato per `X-Forwarded-*` |
| `BBASKET_REGISTRY` | `ghcr.io/babbubba` | registry delle immagini |
| `BBASKET_PROFILE` | `Default` | `Vps` aggiunge `vps.compose.yaml` |
| `BBASKET_LOG_MAX_SIZE` / `BBASKET_LOG_MAX_FILE` | `10m` / `5` | rotazione log |
| `BBASKET_{API,WEB,POSTGRES}_MEM_LIMIT`, `..._CPUS` | illimitati | limiti opzionali |
| `BBASKET_EF_LOG_LEVEL` | `Warning` | livello log EF Core |
| `BBASKET_AI_ENV_FILE` / `BBASKET_AI_KEY_FILE` | `<privata>/ai.env`, `<privata>/ai-api-key` | file AI alternativi |

Il pool Npgsql si imposta nelle stringhe di connessione private (`-DbPoolSize`). La concorrenza Quartz non è configurabile in questa versione (fissa a 1).
