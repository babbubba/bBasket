# Runbook: aggiornamento in-place dell'ambiente personale

Vale per un'installazione esistente (progetto Compose con volumi `postgres`, `receipt-storage`, `data-protection` e cartella privata con segreti) che passa a una nuova versione **senza reinstallare**. Provato in drill isolato il 2026-12-02 (`docs/evidence/20261202-OR-upgrade-drill.md`): da `0.1.0-preview.743eaf5` a `0.1.0-preview.d39764a` (epic OpenRouter), con rollback automatico e manuale.

Cosa viene preservato: database PostgreSQL (account, autorizzazioni, catalogo, storico, scontrini, selezioni AI), originali e immagini (`receipt-storage`), key ring Data Protection (le sessioni restano valide), segreti e certificati TLS (la cartella privata non viene mai rigenerata né sovrascritta), `ai.env`/`ai-api-key`. I volumi Docker non vengono mai eliminati.

## 0. Pre-check (prima di toccare qualcosa, sola lettura)

1. Identificare l'installazione: `docker ps --filter name=<progetto>` e `docker inspect <container> --format '{{index .Config.Labels "com.docker.compose.project.environment_file"}}'` danno cartella privata e progetto. Annotare versione attuale: `<privata>/installed-version` e immagini (`docker ps --format '{{.Names}} {{.Image}}'`).
2. Aprire `<privata>/bbasket.env` e controllare che **non** contenga `BBASKET_COMPOSE_OVERRIDES` con override di immagine (un override che fissa il tag di `api`/`web` vincerebbe sulla nuova versione). Se la installazione è stata avviata a mano con file compose diversi dal bundle (verificare `com.docker.compose.project.config_files` sul container), prima allinearla: gli script usano solo `compose.yaml` del bundle + `BBASKET_COMPOSE_OVERRIDES`.
3. Le immagini target devono esistere: o sono pubblicate su GHCR (`docker pull` ok) oppure sono già nel Docker locale con il tag esatto `ghcr.io/babbubba/bbasket-{api,web}:<versione>` (in tal caso usare `-SkipPull`). `docker image inspect ghcr.io/babbubba/bbasket-api:<versione>` e lo stesso per `web`.
4. Spazio disco per il backup (dump + archivi dei volumi + segreti) sul disco di `<privata>/../backups-<progetto>`.
5. Usare il bundle della **versione target** (cartella `deploy/release` del commit/tag da installare), non quello vecchio: porta il compose con il segreto opzionale `openrouter-api-key`.
6. `Get-BBasketStatus.ps1` (bundle target, con `-PrivateDirectory`/`-ProjectName`) deve dire sano (exit 0). Non aggiornare uno stack già degradato.

## 1. Backup (fatto da Update, ma prenderne uno esplicito è consigliato)

```powershell
./Backup-BBasket.ps1 -PrivateDirectory <privata> -ProjectName <progetto>
```

Copiare la cartella di backup su un altro disco: contiene segreti e key ring. `Update-BBasket.ps1` esegue comunque un backup verificato (manifest + SHA-256) e tiene l'app ferma finché la migrazione non è finita.

## 2. Aggiornamento

```powershell
cd <bundle-versione-target>/deploy/release
./Update-BBasket.ps1 -Version <versione-esatta> -PrivateDirectory <privata> -ProjectName <progetto> [-SkipPull]
```

Attesa di indisponibilità: durata di backup + migrazione + riavvio (pochi minuti per dati piccoli). Exit code: `0` aggiornato; `1` fallito e **già riportato automaticamente** alla versione precedente (o interrotto prima di qualsiasi modifica se il pull fallisce); `2` rollback fallito: eseguire il ripristino manuale stampato (sezione 4).

Note: sul passo di migrazione può comparire `libgssapi_krb5.so.2 ... cannot open shared object file`: è il probe Kerberos di Npgsql, innocuo (la migrazione termina con `Database migrations applied`).

Per la versione `0.1.0-preview.d39764a` (OR) l'unica migrazione EF nuova rispetto a `743eaf5` è `20261202042759_OrAiUsageLedger`: solo `CREATE TABLE processing.ai_usage_budget`, `processing.ai_usage_calls` e 5 indici, nessun `DROP`/`ALTER`/`UPDATE` su tabelle esistenti. Il job Quartz aggiunto viene registrato all'avvio. `openrouter-api-key` viene creato **vuoto solo se manca**; se contiene già una chiave non viene toccato. OpenRouter resta spento finché `Ai__OpenRouter__Enabled=true` non è in `ai.env`.

### Versioni con le impostazioni provider da pannello (ADR-34)

La migrazione `20261202103805_OrProviderSettings` è additiva: crea soltanto `processing.ai_provider_settings` (una riga per provider, vuota dopo l'aggiornamento), nessun `DROP`/`ALTER`/`UPDATE` su tabelle esistenti. A tabella vuota il comportamento è identico al deploy precedente (Fake, Sparky da `ai.env`, Sparky+OpenRouter, OpenRouter solo da deploy). Dopo l'aggiornamento l'API non rifiuta più l'avvio se OpenRouter è abilitato senza chiave: il provider risulta «non configurato».

- **Rollback applicativo senza ripristino dati**: dal pannello «Ripristina deploy» per ciascun provider, oppure `UPDATE processing.ai_provider_settings SET overridden=false, base_url=NULL, enabled=false, api_key_mode='deployment', api_key_protected=NULL, version=version+1` (con SQL diretto riavviare l'API: il pannello invece applica subito; la versione deve solo crescere). Ripristino da backup: elimina la tabella con il database, come per la migrazione OR precedente.
- **Sparky: impostare `Ai__Sparky__AllowedHosts`.** Dopo l'aggiornamento aggiungere in `ai.env` l'host del server llama.cpp (`Ai__Sparky__AllowedHosts=<host>`): è la protezione che impedisce di inviare la chiave a un altro host della LAN dal pannello. Il pannello non accetta mai loopback/`localhost`, e `http` solo con `Ai__Sparky__AllowPrivateHttp=true`. Se il database delle impostazioni non è leggibile i provider configurabili risultano non configurati (non si ricade sui valori del deploy); solo la tabella mancante (prima della migrazione) usa il deploy.
- **Key ring e PFX.** Le chiavi salvate dal pannello sono cifrate con il key ring (`data-protection`) protetto dal PFX. Update, Backup e Restore li conservano insieme al database; non rigenerare PFX/volume (le chiavi diventerebbero illeggibili e si dovrebbero reinserire).
- **Verifica key ring dopo l'aggiornamento** (drill): 1) dal pannello salvare per OpenRouter una chiave di prova (URL predefinito, abilitato) e controllare `hasApiKey=true`; 2) `docker compose restart api` e ricontrollare `hasApiKey=true`, `apiKeyUnreadable=false`; 3) `Backup-BBasket.ps1`, poi `Restore-BBasket.ps1 -Confirm` su un progetto separato e rifare il controllo; 4) `Update-BBasket.ps1 -SkipPull` alla stessa versione e rifare il controllo; 5) chiudere con «Ripristina deploy» (e rimuovere la chiave di prova se non voluta).

### Da 0.1.0-beta.1 a 0.1.0-beta.2 (X4 supermercati e prezzi, OR10)

Si usa la procedura standard (sezioni 0-4), con il bundle `0.1.0-beta.2`: `./Update-BBasket.ps1 -Version 0.1.0-beta.2 -PrivateDirectory <privata> -ProjectName <progetto>`. Rispetto a `0.1.0-beta.1` ci sono **tre migrazioni EF nuove**. Non sono additive: modificano tabelle esistenti. Le estensioni `pg_trgm` e `btree_gist` esistono già dalla migrazione iniziale; queste migrazioni non creano estensioni.

1. **`20261202234549_X4Retailers`** (catalogo dei negozi):
   - **Nuove colonne:**
     - `status` su `catalog.retail_chains`, `catalog.retailer_legal_entities` e `catalog.stores`, NOT NULL. Il default `'Verified'` serve solo a riempire le righe esistenti e poi viene rimosso. I punti vendita non verificati (`is_verified = false`) diventano `Proposed`.
     - `normalized_name` su insegne e società.
     - `address_normalizer_version` sui punti vendita.
     - `etag` su `personal.catalog_operations`.
   - **Indici:**
     - GIN trigram `ix_stores_address_trgm` su `normalized_address`;
     - unico parziale `ux_retail_chains_country_normalized_name` (paese, nome normalizzato);
     - `(country, normalized_name)` sulle società.
   - **Check constraint:**
     - stati ammessi per insegne, società e punti vendita;
     - `is_verified = (status = 'Verified')` sui punti vendita;
     - il codice punto vendita, riscritto sullo stato;
     - i tipi ammessi di `review_items`, `record_meta`, `catalog_proposals` e `catalog_contribution_sources`, ricreati con `RetailChain`, `RetailerLegalEntity` e `Store`.
2. **`20261203042212_X4PrintedMerchantKey`** (scontrini pubblicati):
   - colonne `printed_merchant_key` e `printed_merchant_key_version` su `personal.receipt_revisions`, con un check constraint di coerenza;
   - il trigger di immutabilità `ck_receipt_revision_immutable` viene ricreato con la funzione `personal.guard_receipt_revision_update()`. Una revisione pubblicata resta immutabile; l'unica eccezione è la chiave dell'esercente stampato, che si può scrivere solo per una versione di chiave più alta.
3. **`20261203220747_X4PrintedHandleStoreSearch`** (ricerca e raggruppamento):
   - **Punti vendita:** colonne `search_text` e `search_text_version` su `catalog.stores`, con l'indice GIN trigram `ix_stores_search_text_trgm`.
   - **Revisioni:** colonna `printed_merchant_handle` su `personal.receipt_revisions`, con il suo indice. L'indice sulla chiave viene sostituito da quello sull'handle.
   - **Valorizzazione in SQL:** l'handle delle revisioni che hanno già una chiave viene calcolato direttamente in SQL. Solo per questo `UPDATE` il trigger viene disattivato e subito riattivato.
   - **Vincoli:** due check constraint (chiave e handle insieme; formato della versione `pmkN`) e la versione finale della funzione guardia.

**Backfill eseguiti da `--migrate`** (servizio `migrate`, ruolo owner) subito dopo le migrazioni, nell'ordine seguente. Tutti lavorano a lotti di 500 righe e toccano solo le righe non ancora aggiornate, quindi una seconda esecuzione non cambia nulla.

| Backfill | Cosa fa | Riga di log |
|---|---|---|
| `RetailerKeyBackfill` | Calcola il nome normalizzato delle insegne Verified e delle società; ricalcola `normalized_address` dei punti vendita senza versione del normalizzatore (cioè tutti quelli esistenti) con `address-norm-v1`, lasciando invariato l'indirizzo stampato. Ogni chiave ricalcolata viene registrata nell'audit del catalogo. Due record che con le nuove chiavi diventano indistinguibili non vengono mai uniti: il caso compare al curatore in «Revisione catalogo» → «Record sospesi» (motivo `BackfillKeyCollision`) ed è stampato nel log solo come id. Infine compila `search_text` dei punti vendita senza testo o con una versione diversa della regola. | `Retailer keys recomputed (...)` con i conteggi e le eventuali righe `Retailer key collision` |
| `PrintedMerchantKeyBackfill` | Calcola chiave, versione (`pmk1`) e handle delle revisioni pubblicate senza versione di chiave. Il contenuto delle revisioni non viene toccato. | `Printed merchant keys and handles computed for N receipt revision(s).` |
| Rivalutazione delle fonti prezzo | Già presente in beta.1: rivaluta le fonti dei workspace con l'autorizzazione Prezzi attiva, con le regole della beta.2. Insegne e punti vendita esistenti restano verificati (stato `Verified`), ma la lettura degli sconti di riga è cambiata, quindi lo stato o l'osservazione di alcune fonti può cambiare. Nessuna osservazione viene duplicata: la rivalutazione aggiorna quella esistente. | `Price sources re-evaluated for N workspace(s).` |

**Durata.** Per un'installazione personale la durata resta quella indicata in sezione 2 (backup + migrazione + riavvio). Non è stata misurata su dati reali: idempotenza, ripetibilità e il percorso di aggiornamento da uno schema beta.1 con dati sono coperti dai test di migrazione (`RetailerMigrationTests`, `PrintedMerchantKeyMigrationTests`).

**Verifiche specifiche dopo la sezione 3** (`psql` come in sezione 3, punto 2, con `-c '<query>'`):
- l'ultima migrazione è `20261203220747_X4PrintedHandleStoreSearch`;
- `select status, count(*) from catalog.stores group by 1`: i `Proposed` sono i punti vendita che prima non erano verificati;
- `select count(*) from personal.receipt_revisions where printed_merchant_key_version is null` e `select count(*) from catalog.stores where search_text is null`: entrambi `0`;
- in «La mia spesa», per lo stesso periodo, i totali per valuta sono uguali a quelli annotati prima dell'aggiornamento. Cambia solo il raggruppamento: gli scontrini senza punto vendita verificato sono raggruppati per esercente stampato e non risultano verificati;
- in «Revisione catalogo» → «Insegne e punti vendita», cercare un punto vendita esistente per indirizzo o città: deve essere trovato;
- in «Record sospesi», controllare eventuali voci `BackfillKeyCollision` e decidere: «Ripristina» conferma il record così com'è, «Rendi obsoleto» ritira il duplicato.

**Rollback.**
- Le tre migrazioni vanno solo in avanti. Il rollback è quello automatico di `Update-BBasket.ps1` (exit 1) oppure `Restore-BBasket.ps1` dal backup pre-aggiornamento (sezione 4). I dati creati dopo il backup si perdono.
- **Non avviare un'immagine `0.1.0-beta.1` sullo schema migrato.**
  - Il codice beta.1 non conosce le colonne `status`: insegne, società e punti vendita non hanno più un default, quindi la loro creazione fallisce per la violazione del vincolo NOT NULL.
  - Gli scontrini pubblicati da beta.1 resterebbero senza chiave dell'esercente stampato fino al successivo `--migrate`.
  - Per tornare a beta.1 si ripristina sempre il backup, che riporta insieme schema, dati e versione delle immagini.

### Da 0.1.0-beta.2 a 0.1.0-beta.3 (policy dati OpenRouter ADR-35, evidenza e importi ADR-36)

Procedura standard (sezioni 0-4) con il bundle `0.1.0-beta.3`: `./Update-BBasket.ps1 -Version 0.1.0-beta.3 -PrivateDirectory <privata> -ProjectName <progetto>`. Rispetto a `0.1.0-beta.2` ci sono **quattro migrazioni EF nuove, tutte additive** (nessun `DROP`, nessun `UPDATE` di dati esistenti, nessun backfill nuovo in `--migrate`). La conservazione dell'ambiente personale resta quella delle sezioni 0-4: backup pre-aggiornamento automatico, rollback automatico se un passo dopo il backup fallisce.

1. **`20261204112413_OrDataPolicy`** (ADR-35): colonna `data_mode` NOT NULL in `processing.ai_provider_settings` (le righe esistenti diventano `protected`), colonna `data_policy` nullable in `processing.ai_usage_calls`, due check constraint. Il comportamento di OpenRouter resta quello della beta.2 (`data_collection: "deny"`, `zdr: true`) finché un amministratore AI non sceglie la modalità permissiva dal pannello, con conferma esplicita.
2. **`20261204120532_EvAmountAssociation`**: colonna `amount_association` NOT NULL su `personal.receipt_line_versions` (default `NotAssessed` per tutto lo storico) e check constraint. Lo storico conserva l'idoneità precedente: i prezzi già pubblicati non cambiano. Dalla beta.3 un importo non verificato sulla riga stampata (`Unverified`/`Conflict`) resta privato finché il proprietario non lo modifica o lo conferma.
3. **`20261204120630_EvExtractionDiagnostics`**: due tabelle nuove per la diagnostica dell'estrazione. La modalità è **spenta** per default (`Diagnostics:ReceiptExtraction` / `Diagnostics__ReceiptExtraction__*` da configurazione di deploy, mai dal pannello): nessun oggetto né riga viene creato se non la si abilita.
4. **`20261205011424_AttestationAudit`**: tabella nuova `personal.receipt_amount_attestation_audit` (attore, scontrino, bozza, versione, riga, decisione, revisione, istante; solo identificativi e stati, mai importi o testo) con trigger di immutabilità. Vuota dopo l'aggiornamento: le conferme fatte prima (non esistono nella beta.2: la conferma non aveva interfaccia) non hanno riga.

**Cosa cambia per l'utente:** nelle bozze, le righe con importo da verificare mostrano «Importo da verificare» e il pulsante «Confermo l'importo» (dopo aver controllato la foto); la conferma è registrata nell'audit e, alla conferma dello scontrino, collegata alla revisione pubblicata. Nel pannello Admin AI → Provider → OpenRouter c'è la sezione «Conservazione dei dati». Una ricevuta con importi non verificati non quadra (`NeedsReview`) finché non sono confermati o corretti: è voluto (ADR-36).

**Verifiche specifiche dopo la sezione 3:**
- l'ultima migrazione è `20261205011424_AttestationAudit`;
- `select data_mode, count(*) from processing.ai_provider_settings group by 1` mostra solo `protected` (e nessuna riga se il pannello non è mai stato usato);
- `select count(*) from personal.receipt_amount_attestation_audit` è `0` subito dopo l'aggiornamento;
- `select amount_association, count(*) from personal.receipt_line_versions group by 1` mostra tutto lo storico come `NotAssessed`;
- in «La mia spesa» e «Prezzi» i totali e le osservazioni sono uguali a quelli annotati prima dell'aggiornamento;
- pannello AI → Provider → OpenRouter: «Policy sui dati» protetta, `data_collection: deny`, `zdr: true`.

**Rollback.** Come per la beta.2: le migrazioni vanno solo in avanti, si torna indietro con il backup pre-aggiornamento (`Restore-BBasket.ps1`, sezione 4). **Non avviare un'immagine `0.1.0-beta.2` sullo schema migrato**: il codice precedente non scrive `amount_association` (resterebbe il default `NotAssessed` per le nuove righe, quindi senza il controllo di posizione) né `data_mode`. I dati creati dopo il backup (scontrini, conferme, chiamate AI) si perdono nel ripristino.

## 3. Verifica post-aggiornamento

1. `./Get-BBasketStatus.ps1 ...` exit 0; versione installata e immagini = target; `https://<origin>/accedi` e `/api/v1/ready` 200.
2. Migrazioni: `docker exec <progetto>-postgres-1 psql -U basket_migrator -d basket -t -A -c 'select "MigrationId" from public.__ef_migrations_history order by 1 desc limit 3'` mostra in cima l'ultima migrazione della versione target (`20261202042759_OrAiUsageLedger` per la versione OR, `20261203220747_X4PrintedHandleStoreSearch` per `0.1.0-beta.2`, `20261205011424_AttestationAudit` per `0.1.0-beta.3`).
3. Dati: login con un account esistente (senza reinserire password), elenco scontrini e almeno un originale apribile, catalogo e storico presenti; pannello admin AI: selezioni per specialista invariate; nuova pagina uso AI raggiungibile (budget disabilitato, 0 chiamate).
4. Segreti: `<privata>` invariata (stessi file; `openrouter-api-key` presente), certificato TLS valido (`Get-BBasketStatus.ps1` mostra la scadenza), nessuna reinstallazione della CA sui dispositivi.
5. Conservare la cartella di backup pre-aggiornamento almeno finché la nuova versione non è stata usata per qualche giorno.

## 4. Rollback

Automatico: lo fa `Update-BBasket.ps1` se qualcosa fallisce dopo il backup (exit 1). Manuale (anche giorni dopo, per tornare allo stato pre-aggiornamento):

```powershell
./Restore-BBasket.ps1 -BackupPath <backups-progetto/progetto-<UTC>-v<versione-precedente>> -PrivateDirectory <privata> -ProjectName <progetto> -Confirm [-SkipPull]
```

Verifica manifest, esegue un backup di sicurezza dello stato corrente, ripristina database e volumi (contenuto, non i volumi), reimposta la versione del backup (immagini precedenti) e attende la readiness. Le migrazioni vanno solo in avanti: le tabelle OR spariscono con il ripristino del database. **I dati creati dopo il backup (nuovi scontrini, chiamate AI) si perdono**: sono recuperabili solo dal backup di sicurezza. La cartella privata esistente non viene sovrascritta (segreti correnti, incluso `openrouter-api-key`, restano). Dopo il rollback riverificare come in sezione 3 (con la versione precedente).

**Stack distrutto (volumi assenti):** `Restore-BBasket.ps1` richiede che i volumi esistano. Eseguire prima `Install-BBasket.ps1` con la **cartella privata originale** (stesso PFX e password), poi il Restore. Con un PFX/cartella privata nuovi le chiavi API salvate dal pannello (ADR-34) risultano illeggibili (`apiKeyUnreadable=true`, nessun fallback) e vanno reinserite. Evidenza: `docs/evidence/20261202-OR09-keyring-drill.md`.

Riprovare l'aggiornamento dopo un rollback è sicuro: la migrazione è basata sulla cronologia EF e si riapplica da zero (provato).
