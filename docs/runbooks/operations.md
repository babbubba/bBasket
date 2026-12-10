# Runbook operativo — stack locale Docker

Ambito: Slice 01, ambiente privato protetto (stack Compose in `compose.yaml`), un operatore. Non è un runbook di rilascio pubblico né di cloud. Provisioning account: [identity-provisioning](identity-provisioning.md). Avvio e PWA su smartphone: [deploy/local/README.md](../../deploy/local/README.md). Prova di restore effettiva: [evidenza T34](../evidence/20261201-T34-security-restore.md).

Convenzione: ogni comando parte dalla radice del repository, in PowerShell 7. I valori tra `<...>` sono segnaposto; nessun segreto, indirizzo privato o dato reale compare in questo file o nel repository.

## 1. Avvio e salute

| Passo | Comando / controllo |
|---|---|
| Segreti e certificati (una volta) | `./deploy/local/Initialize-LocalDev.ps1 -PrivateDirectory <cartella-privata-nuova>` e `$env:BBASKET_PRIVATE_DIR = '<cartella-privata>'` |
| Stack | `docker compose --project-name <progetto> up -d --build --wait` (le variabili `BBASKET_HTTPS_PORT`, `BBASKET_EDGE_SUBNET`, `BBASKET_PROXY_IP`, `BBASKET_PUBLIC_ORIGIN` devono essere distinte da quelle di altri stack in esecuzione; controllare `docker network ls` e `docker network inspect`) |
| Liveness | `GET /api/v1/health` risponde `200` anche senza sessione (solo `{"status":"ok"}`) |
| Readiness | `GET /api/v1/ready`: `200` se Identity è configurata, PostgreSQL raggiungibile e lo scheduler Quartz è attivo; `503` altrimenti. Nessun dettaglio nel corpo |
| Da container | `docker compose --project-name <progetto> exec -T web curl --fail --cacert /run/secrets/tls_root_certificate https://localhost:8443/api/v1/ready` |
| Log | `docker compose --project-name <progetto> logs api`. I log contengono solo esiti, conteggi e tipi di errore. Vedi §6 |

Ordine dei servizi: `postgres` (healthy) → `migrate` (one-shot, ruolo proprietario) → `api` → `web` (nginx, unica porta pubblicata, solo loopback o l'indirizzo privato scelto). `api` e `postgres` non hanno porte sull'host. Una sola istanza `api` esegue lo scheduler Quartz: non scalare a più repliche.

Fermare: `docker compose --project-name <progetto> down` conserva i volumi (`postgres`, `receipt-storage`, `data-protection`). `down --volumes` li cancella: solo dopo un backup verificato.

## 2. Migrazioni

- Il servizio `migrate` esegue `bBasket.Api --migrate` con il ruolo `basket_migrator`; il runtime (`basket_runtime`) ha solo DML e nessun DDL. Le migrazioni EF sono solo in avanti (nessun `down`).
- `--migrate` applica le migrazioni pendenti e poi rivaluta le fonti di prezzo (`--backfill-prices`): idempotente, non riattiva fonti revocate né ritirate (verificato nella prova di restore, §4).
- Aggiornamento di un dato da conservare: backup (§3) → `docker compose --project-name <progetto> build` → `up -d --wait` (il servizio `migrate` parte prima di `api`). In caso di errore il rollback è un restore del backup (§5), non una migrazione inversa.
- Prova di upgrade su dati reali ripristinati: ripristinare in un progetto nuovo con l'immagine nuova (il restore esegue `migrate` con `-Start`); già eseguita da un database a schema T28 verso lo schema corrente (2 migrazioni pendenti), vedi evidenza.

## 3. Backup

`./deploy/local/Backup-Local.ps1 -Project <progetto> -OutputDirectory <nuova-cartella-backup>`

Comportamento: ferma `web` e `api` (quindi anche Quartz, nessuna scrittura in corso) → `pg_dump` in formato custom (snapshot coerente di tutti gli schemi: `public`, `catalog`, `personal`, `processing`, `quartz`) → archivia i volumi `receipt-storage` (originali e derivati, chiavi GUID opache per workspace) e `data-protection` (key ring cifrato) allo stesso istante → `blobs.sha256` con l'hash di ogni blob → `manifest.json` (conteggi di riga per tabella, livello di migrazione, hash di ogni file, nessun segreto) → riavvia ciò che ha fermato. L'indisponibilità dura quanto la copia. `-KeepStopped` lascia fermo lo stack.

Cosa il backup NON contiene, volutamente: la cartella privata (`BBASKET_PRIVATE_DIR`: password PostgreSQL, stringhe di connessione, PFX di Data Protection e relativa password, chiave e certificato TLS) e la chiave di Sparky. Conservarla separatamente, accessibile al solo operatore, con una copia offline. Senza il PFX il key ring non si decifra: le sessioni precedenti diventano invalide (gli utenti rifanno login), nessun dato applicativo si perde.

Politica T04 §9: locale cifrato, 14 giornalieri e 4 settimanali. Il cifrario e la rotazione del supporto sono a carico dell'operatore (per esempio un volume cifrato dall'OS). Non automatizzato in questa Slice. Il backup contiene dati privati (originali degli scontrini): trattarlo come tale e non copiarlo in Git, ticket o chat.

## 4. Restore (effettivo, in progetto nuovo)

`./deploy/local/Restore-Local.ps1 -Project <progetto-nuovo> -BackupDirectory <cartella-backup> [-Start]`

Prerequisiti: stessa `BBASKET_PRIVATE_DIR` dello stack di origine, progetto/porta/subnet liberi, nessun volume del progetto nuovo. Lo script si rifiuta se il progetto esiste già.

1. Verifica gli hash dei file del backup rispetto al manifest.
2. Crea i volumi e avvia solo PostgreSQL su volume nuovo (lo script di init crea ruoli, schemi e privilegi).
3. `pg_restore --clean --if-exists --no-owner --exit-on-error`; estrae i tar dei volumi con proprietari numerici.
4. Verifica prima di avviare l'applicazione: livello di migrazione, conteggi di riga di ogni tabella, `sha256sum --check` di tutti i blob.
5. Senza `-Start` si ferma qui (stack non operativo): usare questo stato per il controllo del §5. Con `-Start` esegue `migrate` (migrazioni pendenti e rivalutazione fonti) e avvia `api` e `web`.

Prova eseguita il 2026-12-01 con dati sintetici, database a schema più vecchio, stack distrutto con i suoi volumi, restore in un progetto nuovo: dati, originale (byte identici), sessione precedente al backup (key ring) e revoche (autorizzazione Price e fonti ritirate) mantenuti; nessuna fonte riattivata; migrazioni pendenti applicate. Dettagli in [evidenza](../evidence/20261201-T34-security-restore.md). Ripetibile con `./tests/smoke/Invoke-RestoreDrill.ps1 -PrivateRoot <cartella-privata> -Port <porta-libera> -Subnet <subnet-libera> -ProxyIp <ip-nella-subnet> [-SourceApiImage <immagine-api-piu-vecchia>]`.

## 5. Dopo un restore o un rollback: riconciliazione prima di riaprire

Il backup è un punto nel tempo. Tutto ciò che è accaduto dopo non c'è: scontrini, ma anche **revoche di autorizzazione, ritiri di fonti e cancellazioni richieste dopo lo snapshot**. Il registro minimo separato di revoche/purge previsto da T04 §9 non esiste ancora (rischio residuo, §9). Procedura:

1. Ripristinare senza `-Start`; non esporre l'API (scheduler fermo, nessun job riprende).
2. Se si conoscono revoche o purge avvenute dopo lo snapshot (log operatore, ticket del proprietario, backup più recente anche parziale), ripeterle prima di aprire: avviare con `-Start`, per ogni workspace interessato eseguire `PUT /api/v1/contributions/<Catalog|Alias|Nutrition|Price>` con `{"authorized": false}` (idempotente, ritira fonti e prezzi nella stessa transazione) e rieseguire le cancellazioni di byte del §7. Controllare con `GET /api/v1/contributions` e `GET /api/v1/contributions/price-sources`.
3. Verificare con un account di prova: login, `GET /api/v1/ready`, un originale noto (hash), `GET /api/v1/market/prices` coerente con le autorizzazioni attive.
4. Solo allora esporre il proxy sull'indirizzo definitivo e comunicare agli utenti la finestra di dati persi.

## 6. Log, segreti e configurazione (stato verificato in T34)

- Configurazione: `appsettings.json` contiene solo `Backend:ServiceName`. Stringhe di connessione, password del certificato e chiavi arrivano da file montati come secret (`BBASKET_CONFIG_DIRECTORY=/run/secrets`, key-per-file). `.local-dev/` è ignorato da Git; CI esegue gitleaks sul repository (`dir`) e T34 lo ha rieseguito: nessun finding.
- Log applicativi: solo conteggi, durate, codici di esito e tipo di eccezione (`AiHarness`, resolver, classificatore, estrazione nutrizionale, dispatcher). Nessun testo di scontrino, nome di riga, output grezzo del modello né immagine. L'output grezzo del provider non entra nei log né nel database applicativo; è persistito solo nella diagnostica strutturata opt-in (§11), nello storage privato con TTL. Il checkpoint di estrazione conserva `TranscriberText` e `AlternativeText` (testo stampato letto dal trascrittore, dato privato come l'estrazione). Il dettaglio di uno schema non valido riporta solo parole chiave e percorsi dal contratto, non valori.
- `--provision-account` e `--sweep-storage` stampano messaggi fissi senza dati.
- Non abilitare mai `EnableSensitiveDataLogging` o livelli `Debug`/`Trace` su `Microsoft.EntityFrameworkCore` in un ambiente con dati reali: i parametri SQL conterrebbero contenuti privati.
- Gestione dei segreti: sempre file nella cartella privata, mai variabili d'ambiente in chiaro in `docker-compose` committati, mai nei commit, nelle fixture, negli screenshot o nei report. Placeholder consentiti nei documenti: `<cartella-privata>`, `<progetto>`, `<indirizzo IPv4 privato dell'host>`.

## 7. Conservazione e cancellazione esplicita

| Dato | Politica | Stato implementato |
|---|---|---|
| Originali degli scontrini (immagine, con EXIF) | Nessun TTL. Restano finché non c'è cancellazione esplicita autorizzata. Includono scontrini annullati (void), revisioni e bozze annullate | Nessuna API o job li cancella, per scelta. Verificato da test: `void` di uno scontrino confermato lascia l'originale leggibile e immutato; un anno dopo (mtime a −400 giorni) lo sweep non lo tocca e rimuove solo gli orfani di uno staging annullato; «scarta» di una cattura nutrizionale ritira le sue foto dalle API senza cancellare il file |
| Derivati (JPEG ridimensionato per l'AI) | Conservati finché referenziati | Non purgati automaticamente |
| Derivato normalizzato della pagina (G4, ADR-37) e riga di geometria `personal.receipt_page_geometries` | Stessa protezione dei derivati (oggetto privato del workspace). L'oggetto è conservato finché la sua riga di geometria lo referenzia; la riga (matrici, metriche, righe stampate in coordinate; nessun testo né pixel) non ha TTL | Non purgati automaticamente. Una riga cancellata rende l'oggetto orfano, rimosso dallo sweep; la pagina viene rianalizzata alla prossima estrazione. Una riga con oggetto mancante o alterato viene sostituita automaticamente |
| Staging di upload non completati | Scade a 24 h dall'ultimo uso; metadati terminali 7 giorni; file orfani dopo 48 h | Solo con il comando di manutenzione `bBasket.Api --sweep-storage` (§8): **non è schedulato**, va eseguito dall'operatore |
| Output grezzo AI / testo OCR | Non nei log né nel database applicativo; persistito solo dalla diagnostica opt-in (riga seguente). Il checkpoint di estrazione tiene `TranscriberText`/`AlternativeText` | Nessun payload grezzo nei log; il testo letto resta nel checkpoint privato del job |
| Diagnostica strutturata dell'estrazione (ADR-36) | Disattivata di default; se attivata, per job: JSON per stadio nello storage privato del workspace, TTL 72 h (massimo 336 h), nessuna cifratura applicativa (D6) | Job Quartz `extraction-diagnostics-purge` ogni 15 minuti (registrato con `Processing:Enabled=true`) **e** purge eseguito da `bBasket.Api --sweep-storage`, quindi il TTL regge anche senza scheduler (§11). Un oggetto già assente conta come cancellato; un oggetto non cancellabile non blocca gli altri |
| Idempotenza (`receipt_operations` e simili) | 7 giorni dopo lo stato terminale | Rimosse dallo sweep |
| Backup | 14 giornalieri + 4 settimanali, cifrati dall'operatore | Manuale (§3) |

**Purge su richiesta del proprietario (differito, procedura operatore).** Non esiste un'API né un comando di purge; l'unico percorso approvato è questo, su richiesta verificata del proprietario fuori banda, e mai per un semplice `void`:

1. Registrare la richiesta (chi, quando, workspace) nel registro privato dell'operatore.
2. Fare revocare dal proprietario (o revocare l'operatore con le API admin dell'account) le autorizzazioni Catalog, Alias, Nutrition e Price: le fonti diventano `Revoked`/ritirate e i record globali senza altra fonte escono da Verified (`SourceRevoked`) nella stessa transazione. Questo vale anche dopo il purge e va ripetuto dopo un restore (§5).
3. Disattivare l'accesso: `update personal.workspaces set is_active=false` e `update personal.workspace_accesses set is_active=false` per il workspace (effetto dalla richiesta successiva; il lavoro in coda non produce più effetti).
4. Fermare `api`, cancellare la directory `<volume receipt-storage>/<workspaceId in formato N>/` (originali, derivati e derivati normalizzati) ed eseguire `bBasket.Api --sweep-storage` per i riferimenti rimasti; cancellare anche le righe di geometria del workspace (`delete from personal.receipt_page_geometries where workspace_id = '<id>'`: non contengono testo né pixel, ma descrivono le pagine); riavviare.
5. Le righe di database restano (ledger, audit e revisioni sono immutabili per vincolo): l'aggregato è illeggibile ma presente fino al purge dei record, **non ancora implementato**. Gli originali ora mancanti rispondono `404` (test `Originals_have_no_ttl_survive_void_and_sweep_and_purged_bytes_answer_404`).
6. I backup già fatti contengono ancora i byte, anche oltre il TTL (per esempio la diagnostica scaduta dopo 72 h resta nei backup del volume `receipt-storage` fino alla loro rotazione di 14 giornalieri + 4 settimanali, quindi fino a circa 4 settimane): scadono secondo la politica di rotazione; non ripristinare un backup precedente al purge senza ripetere i passi 3–4 e il purge della diagnostica.

## 8. Manutenzione periodica

| Frequenza | Azione |
|---|---|
| Settimanale (o dopo molti upload interrotti) | `docker compose --project-name <progetto> run --rm --no-deps api --sweep-storage` con il volume `receipt-storage` e il database dello stack |
| A ogni aggiornamento | Backup → build → `up -d --wait` → readiness → smoke manuale (login, un originale, mercato) |
| Entro 90 giorni | Il certificato TLS locale scade (CA e foglia); rigenerare con `Initialize-LocalDev.ps1` in una nuova cartella e ruotare la CA fidata sui dispositivi |
| Su sospetto | §10 |

## 9. Deviazioni e rischi residui (T34)

| ID | Severità | Rischio | Mitigazione attuale |
|---|---|---|---|
| R1 | Media | Registro separato di revoche/purge non implementato: un restore ripristina anche autorizzazioni e fonti come erano allo snapshot | Procedura §5 (restore senza `-Start`, ripetizione manuale delle revoche, API non esposta); backup prima di ogni purge |
| R2 | Media | Nessuna API/comando di purge degli originali né dei record; purge manuale | Procedura §7; `workspace` disattivato rende i dati illeggibili all'app |
| R3 | Bassa | `--sweep-storage` non schedulato | Esecuzione settimanale a cura dell'operatore (§8); i file orfani sono privati e non raggiungibili da API |
| R4 | Bassa | Un'eccezione database non gestita viene registrata dal middleware con il messaggio di Npgsql, che può citare un valore di colonna (violazioni di unicità) | Le violazioni note sono già mappate a 4xx senza log di eccezione; log solo sulla rete privata; `Microsoft.EntityFrameworkCore` a livello predefinito |
| R5 | Info | Un client che invia un `Content-Type` diverso da `multipart/form-data` a `PUT /receipt-uploads/{id}/pages/{n}` riceve `415` prima dell'autenticazione (routing per tipo di contenuto) | Nessun dato esposto; la rotta non esiste per altri tipi |
| R6 | Info | Nessun penetration test esterno, nessuna matrice esaustiva, backup cifrato e rotazione a carico dell'operatore, nessun test su infrastruttura cloud | Fuori ambito T34; checklist cloud futura soltanto |

## 10. Incidenti: prime azioni

| Evento | Azione |
|---|---|
| Sospetta compromissione di una sessione | Disattivare l'utente (`update personal.asp_net_users set is_active=false`) o ruotare lo security stamp (`UserManager.UpdateSecurityStampAsync`): ogni cookie emesso prima viene rifiutato dalla richiesta successiva; `DELETE /api/v1/auth/session` fa lo stesso per la propria sessione |
| Password o stringa di connessione trapelata | `ALTER ROLE` sul database per il ruolo interessato, aggiornare il file corrispondente nella cartella privata, `docker compose up -d --force-recreate api migrate`; rigenerare e riavviare |
| PFX di Data Protection o chiave TLS trapelata | Rigenerare con `Initialize-LocalDev.ps1` in una cartella nuova, sostituire PFX e password, svuotare il volume `data-protection` (tutte le sessioni decadono), ridistribuire la CA |
| Chiave Sparky trapelata | Ruotarla sul servizio remoto; sostituire il secret montato (`sparky-api-key`) e ricreare `api`. Nessuna inferenza cloud automatica esiste come ripiego |
| Esposizione di dati privati / richiesta di cancellazione | §7 purge, poi revoche (§7 passo 2) e verifica che il mercato condiviso non contenga più le fonti (`GET /api/v1/market/prices`) |
| Dati corrotti o aggiornamento fallito | Rollback = restore (§4 e §5) di un backup precedente in un progetto nuovo; il progetto guasto resta per l'analisi e si cancella dopo |
| 503 dalla readiness | `docker compose ps`, log di `api` e `postgres`; i job interrotti vengono ripresi dalla riconciliazione Quartz all'avvio |

Non allegare a ticket o chat log con dati reali, originali o dump: usare conteggi, ID e hash.

## 11. Diagnostica strutturata dell'estrazione (ADR-36, EV05)

Strumento dell'operatore per capire perché una lettura è sbagliata. **Disattivato di default**, non attivabile dal pannello admin AI: solo configurazione di deploy.

| Variabile (appsettings `Diagnostics:ReceiptExtraction:*`) | Default | Note |
|---|---|---|
| `Diagnostics__ReceiptExtraction__Enabled` | `false` | Solo `true` valido; qualsiasi altro valore = spento. Richiede riavvio di `api` |
| `Diagnostics__ReceiptExtraction__RetentionHours` | `72` | Mancante o ≤ 0 = 72; oltre 336 = 336 |
| `Diagnostics__ReceiptExtraction__MaxBytesPerJob` | `4194304` | Tra 64 KiB e 32 MiB; un singolo artefatto al massimo un quarto |

Esempio (nessun segreto): `Diagnostics__ReceiptExtraction__Enabled=true`, `Diagnostics__ReceiptExtraction__RetentionHours=72`.

- **Contenuto per job, segmento e tile:** SHA-256 e dimensione dell'immagine della tile (mai i byte), contratto/versione/provider/modello e testo delle istruzioni e dello schema, prompt dell'interprete, risposte grezze del trascrittore e dell'interprete, layout letto/raffinato/fuso, evidenza canonica, esiti spaziali, estrazione assemblata, riepilogo del ledger, anomalie. **Sono dati privati dello scontrino**: stessa protezione degli originali (storage privato del workspace, nessuna cifratura applicativa, decisione D6). Mai chiavi o header del provider.
- **Dove:** oggetti nello storage del workspace (chiavi opache) e indice `processing.receipt_extraction_diagnostics` (id, hash, dimensioni, scadenza; nessun testo). Un fallimento della cattura viene solo loggato (stadio, id, tipo di eccezione) e non cambia né fa fallire il job.
- **Lettura (solo API, nessuna UI):** `GET /api/v1/receipts/{receiptId}/jobs/{jobId}/diagnostics` (elenco) e `.../diagnostics/{artifactId}` (JSON). Serve la capability `AiConfigurationAdmin` **e** l'appartenenza al workspace proprietario dello scontrino; un altro workspace riceve 404. 404 anche se la funzione è spenta o l'artefatto è scaduto. Ogni lettura scrive una riga in `processing.receipt_extraction_diagnostic_access` (attore, job, artefatto, ora; mai contenuto) prima di restituire i dati.
- **Scadenza:** il job Quartz `extraction-diagnostics-purge` (gruppo `processing-maintenance`, ogni 15 minuti) cancella prima l'oggetto, poi la riga d'indice, anche con la cattura spenta. `bBasket.Api --sweep-storage` esegue lo stesso purge prima dello sweep (garanzia del TTL con `Processing:Enabled=false`) e non tocca gli oggetti ancora indicizzati e non scaduti. Se un oggetto non è cancellabile la riga resta e viene ritentata alla run successiva, senza fermare le righe seguenti; un oggetto o una cartella già assenti contano come cancellati.
- **Cancellazione anticipata (su richiesta del proprietario):** impostare `expires_at = now()` sulle righe del job e attendere il purge (o eseguire lo sweep dopo aver cancellato le righe); disattivare `Enabled` non cancella nulla di per sé.
- **Backup:** i backup del database contengono solo l'indice; i byte stanno nel volume `receipt-storage`, quindi seguono la rotazione dei suoi backup.
- **Scelta di contratto (D7):** le route diagnostiche sono volutamente fuori da `api-v1.json` (solo API per l'amministratore, nessuna UI né client generato).
- **Audit dell'attestazione:** l'attestazione dell'importo di una riga (ADR-36, D2) scrive una riga persistente in `personal.receipt_amount_attestation_audit` (attore, scontrino, bozza e sua versione, riga, decisione, ora; `revision_id` valorizzato alla conferma della bozza) e nel log applicativo l'evento `ReceiptAmountAttested` (3601) con attore, scontrino, bozza, riga e ora, mai importi o testo; l'importo pubblicato resta marcato `Attested` nella revisione. La tabella è append-only e ha la conservazione dello scontrino; nessuna API di lettura.

## 12. Normalizzazione geometrica della pagina (ADR-37, G4)

Prima della trascrizione ogni pagina viene analizzata (OpenCV, solo pixel già decodificati) e, se l'esito è `Applied`, trascritta sull'immagine raddrizzata e ritagliata; tutto ciò che viene salvato resta nello spazio del derivato corrente.

| Variabile (appsettings `Imaging:Normalization:*`) | Default | Note |
|---|---|---|
| `Imaging__Normalization__Enabled` | `true` | Interruttore di rollback. Solo `true` o `false`: qualsiasi altro valore ferma l'avvio di `api`. Richiede riavvio |
| `Imaging__Normalization__Threads` | `1` | Thread OpenCV, intero 1–4; fuori intervallo ferma l'avvio |
| `Imaging__Normalization__MaxPixels` | `6000000` | Pixel massimi del derivato analizzato, 4 096–6 000 000 (solo riduzione); fuori intervallo ferma l'avvio |

- **Rollback:** `Imaging__Normalization__Enabled=false` e ricreare `api`. Nessuna analisi nuova, nessuna vista normalizzata (`images[].normalized` assente, endpoint `.../normalized` 404), trascrizione sul derivato. I job già avviati che avevano fissato una pagina sul normalizzato la completano sul normalizzato (spazio fissato per job, ADR-37 §11): i segmenti già letti non vanno persi. Righe e oggetti esistenti restano e tornano visibili riattivando l'interruttore.
- **Costo:** una pagina normalizzata non richiede mai più segmenti né chiamate del derivato (ADR-37 §10).
- **Log:** esito, motivo, dimensioni e tempi dell'analisi; mai contenuto.
- **Aggiornamenti:** un aggiornamento di OpenCvSharp4/runtime nativo o di SkiaSharp richiede l'incremento della versione della geometria (ADR-37 §12); non riusare righe calcolate con librerie diverse.

## 13. Sospensione della pubblicazione automatica dei prezzi (ADR-36, addendum 2026-12-09)

Opzione di solo deploy `PricePublication:TrustExtractedAmounts`, non modificabile dal pannello né da API. Decisione temporanea fino alla chiusura di R1, R2 e R3 ([review 2026-12-08](../reviews/20261208-GEO-consolidated-amount-integrity.md), [analisi 2026-12-09](../reviews/20261209-GEO-INT-price-publication.md)).

| Valore | Effetto |
|---|---|
| assente o `false` (default) | Nei prezzi condivisi entrano solo gli importi digitati (`Manual`) o confermati riga per riga (`Attested`) dal proprietario. Le righe `Verified` e `NotAssessed` restano `PendingReview` con motivo `AutomaticPublicationSuspended`; il proprietario può confermarle una alla volta dalla revisione dello scontrino («Confermo l'importo»), con audit persistente. Le righe con uno sconto di riga restano `PendingReview` con motivo `DiscountPublicationSuspended` (lo sconto è estratto e non si può confermare): per loro non c'è conferma, lo scontrino si conferma normalmente |
| `true` | Comportamento `eligibility-v2` identico a prima |

- **Dove si imposta.** Variabile `BBASKET_PRICE_TRUST_EXTRACTED_AMOUNTS` dello stack (file `.env`, variabili dello stack Portainer, `bbasket.env` del rilascio). Il compose la passa come `PricePublication__TrustExtractedAmounts` **sia a `migrate` sia ad `api`**: i due servizi devono vedere lo stesso valore, perché il backfill di `--migrate` rivaluta tutte le fonti. Non metterla in `ai.env`: lì sarebbe ignorata (vince la voce `environment` del compose, cioè il default sicuro). Un valore non booleano impedisce l'avvio dell'API.
- **Default sicuro senza modifiche.** Con la variabile non impostata il compose passa `false`: non serve cambiare nulla per ottenere la sospensione.
- **Applicarla alle fonti esistenti.** Dopo ogni cambio del valore, ricreare lo stack (`docker compose --project-name <progetto> up -d --wait`): il servizio `migrate` esegue `--migrate`, che include `--backfill-prices` e rivaluta le fonti dei workspace con l'opt-in prezzi attivo. In alternativa, solo la rivalutazione: `docker compose --project-name <progetto> run --rm migrate --backfill-prices`, poi riavviare `api`. Con `false` le osservazioni nate da righe `Verified`/`NotAssessed` vengono disattivate (fonte `PendingReview`), quelle `Manual`/`Attested` restano.
- **Tornare indietro.** Impostare `BBASKET_PRICE_TRUST_EXTRACTED_AMOUNTS=true`, ricreare lo stack (o `run --rm migrate --backfill-prices` + riavvio di `api`): le stesse fonti tornano `Published` e riattivano la stessa osservazione (stesso id, nessun duplicato). Farlo solo dopo la chiusura di R1–R3 o con decisione esplicita del committente.
- **Importo svuotato.** In entrambe le modalità, svuotare l'importo di una riga digitata o confermata la riporta a `Unverified` (l'importo estratto torna visibile e va confermato di nuovo). Le righe salvate prima di questa correzione con `Manual` ma senza importo del proprietario sono lette come `Unverified`: il backfill successivo al deploy (servizio `migrate`) le ritira dal mercato.
- **Righe con sconto o altro componente.** Con `false` una riga prodotto con uno sconto collegato resta privata (`DiscountPublicationSuspended`); con un altro componente collegato (per esempio un arrotondamento letto dalla foto) o con un netto diverso dall'importo mostrato resta privata con `AdjustmentPublicationSuspended`. Per queste righe non si propone l'attestazione; lo scontrino si conferma normalmente.
- **Verifica.** `GET /api/v1/contributions/price-sources?reason=AutomaticPublicationSuspended` (e `reason=DiscountPublicationSuspended`, `reason=AdjustmentPublicationSuspended`, diagnostica del proprietario) elenca le fonti sospese. In SQL di sola lettura, mentre l'opzione è `false` la query seguente deve restituire 0. L'etichetta `Manual`/`Attested` da sola non basta: la query controlla che l'importo condiviso sia esattamente quello della riga, che sia del proprietario (digitato, oppure confermato con audit) e che nessuno sconto di riga lo modifichi. La stessa query è nei test (`PriceGatingTests`).

  ```sql
  SELECT count(*)
  FROM personal.price_observation_sources s
  JOIN personal.receipt_line_versions l ON l.id = s.line_version_id
  LEFT JOIN pricing.price_observations o ON o.id = s.observation_id
  WHERE s.status = 'Published'
    AND NOT (
      o.market_comparable_amount IS NOT DISTINCT FROM coalesce(l.manual_line_amount, l.printed_amount)
      AND NOT EXISTS (SELECT 1 FROM personal.economic_components c
          WHERE c.snapshot_id = l.snapshot_id AND c.is_published AND c.kind <> 'Base' AND c.line_version_id = l.id)
      AND ((l.amount_association = 'Manual' AND l.manual_line_amount IS NOT NULL)
        OR (l.amount_association = 'Attested' AND EXISTS (SELECT 1 FROM personal.receipt_amount_attestation_audit a
            WHERE a.receipt_id = l.receipt_id AND a.line_identity_id = l.line_identity_id AND a.decision = 'Attested'))));
  ```

  Un valore diverso da 0 con l'opzione `false` indica fonti pubblicate prima del deploy: eseguire `run --rm migrate --backfill-prices` e ripetere la query.
