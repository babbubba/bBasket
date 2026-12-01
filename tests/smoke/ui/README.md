# Stack UI isolato

Lo stack usa Compose, Identity e PostgreSQL, con AI fake e pubblicazione HTTPS esclusivamente su `127.0.0.1`. Ogni worktree che esegue lo script ha un proprio stato locale, con nome progetto, tag applicativi, rete, volumi, CA e account sintetici dedicati. `Start-UiStack.ps1` verifica readiness e accesso alle API prima di dichiarare lo stack pronto.

Eseguire da PowerShell 7, con Docker Compose che supporta `!override`, Node.js (stessa versione del Web.Dockerfile), Chrome di sistema e un modulo Playwright già disponibile. L'immagine PostgreSQL con digest fissato in `compose.yaml` deve essere presente localmente. Avviare build e browser quando la macchina dispone delle risorse necessarie.

```powershell
pwsh -File tests/smoke/ui/Start-UiStack.ps1 -Port 58713
```

Al primo avvio, lo script compila l'API dal worktree che contiene lo script e la web app dal worktree selezionato con `-FrontendPath` (di default lo stesso). Riutilizza i tag dell'istanza agli avvii successivi. `-RebuildApi` e `-RebuildWeb` forzano il build del servizio corrispondente. `-SkipBuild` richiede i tag già presenti. Con `-ApiBaseImage <tag-locale>` è possibile fornire esplicitamente un'immagine API compatibile di provenienza verificata. Lo script la associa al tag del progetto senza modificare il tag sorgente. Per la verifica del ramo usare il build da sorgente.

Su una macchina condivisa si può serializzare il build Angular sul sistema host. Dopo `npm run api:check` e `npm run build` in `src/frontend`, passare `-BuiltFrontendPath src/frontend/dist/bbasket/browser` allo script avviato dalla radice. Compose serve quell'output con la stessa versione di Nginx e lo stesso file di configurazione del build standard. Passare di nuovo il percorso dopo ogni build per aggiornare l'immagine del progetto UI.

Usare il percorso `stack.json` stampato dallo script. Lo stato e gli output risiedono sotto `%LOCALAPPDATA%\bBasket\private\ui-redesign\stacks`. Un nuovo stack assegna ad A `CatalogCurator`, `AiConfigurationAdmin` e `ConfirmReceiptDiscrepancy`, necessaria allo smoke di rettifica. B ha un proprio workspace e nessuna capability amministrativa. Il seed verifica che B possa leggere il mercato condiviso e riceva `404` leggendo la bozza di A. Gli script Node convalidano la CA specifica del progetto. Chrome usa il pin SPKI della sola foglia dello stack; il trust store di Windows non viene modificato.

```powershell
$state = '<percorso stack.json stampato da Start-UiStack.ps1>'
node tests/smoke/ui/seed-ui-data.mjs $state
node tests/smoke/ui/capture-ui-shots.mjs $state
```

Passare il percorso `playwright-core/index.mjs` come secondo argomento se il modulo disponibile è diverso da quello in `%LOCALAPPDATA%\bBasket\private\ui-redesign\tools\node_modules\playwright-core`. Gli script accettano anche `PLAYWRIGHT_MODULE` e `BBASKET_CHROMIUM_PATH`. Il seed usa Chrome per salvare il PNG di uno scontrino scritto con dati sintetici. Le scritture passano per le API con sessione Identity, CSRF, ETag e chiavi idempotenti sui percorsi che le supportano. Usare un solo processo di seed alla volta. Un retry immediato riprende lo stato salvato. Una sessione di upload aperta dura 24 ore. Le chiavi idempotenti di mutazione scontrino durano 7 giorni.

Le catture salvano PNG e `report.json` privati in `shots/<timestamp>`, a 1440, 1920, 768, 390 e 375 px in chiaro e scuro. Il report registra le schermate catturate e l'eventuale eccedenza orizzontale misurata nella vista principale. `--baseline` usa la navigazione esistente prima del redesign, con elenco su `/` e acquisizione aperta dal pulsante. La cattura di default usa `/?vista=scontrini`, `/?vista=acquisisci` e il link profondo `/?scontrino=<id-sintetico>`. Le catture aprono anche spesa, acquisti, mercato, catalogo, nutrizione, proposte, revisione catalogo, impostazioni e admin AI. I PNG richiedono revisione visiva contro i mockup del design system.

```powershell
pwsh -File tests/smoke/ui/Stop-UiStack.ps1
```

Lo stop conserva i volumi e i file privati. Dopo un'interruzione, ripetere `Start-UiStack.ps1` dallo stesso worktree e con lo stesso stato. Le credenziali sono scritte prima del provisioning: al riavvio lo script verifica ciascun account, crea quelli mancanti e si ferma se account, workspace o API risultano incompatibili. Se un file segreto è danneggiato, ripristinare il file originale. `Stop-UiStack.ps1 -RemoveVolumes` elimina i volumi del solo progetto di questo worktree e ritira `stack.json`. Il prossimo avvio genera un progetto e credenziali nuovi. I tag isolati e gli output privati del progetto ritirato restano disponibili per eventuale pulizia separata.
