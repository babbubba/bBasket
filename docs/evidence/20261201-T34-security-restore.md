# T34 — revisione sicurezza e restore effettivo

Data: 2026-12-01. Branch `feature/t34-security-restore` da `dev` `1c265ad`. Ambito: M6, R-03, R-09, R-12, R-14; verifica a rischio, nessun penetration test esterno, nessuna matrice esaustiva. Dati: solo sintetici; nessuna foto reale; l'unico file immagine usato è l'icona dell'app. Artifact privati (segreti, backup, log del drill) restano fuori dal repository. [Runbook operativo](../runbooks/operations.md) · [handoff](../handoffs/20261201-T34-security.md).

## 1. Autorizzazione HTTP

`tests/bBasket.Api.Tests/AuthorizationMatrixTests.cs` enumera le rotte dall'`EndpointDataSource` dell'host di test (97 operazioni in OpenAPI; il test pretende almeno 90 rotte e 86 private), quindi un endpoint nuovo non può comparire senza essere classificato.

| Controllo | Esito |
|---|---|
| Rotte con `AllowAnonymous` = esattamente `GET /health`, `GET /ready`, `GET /auth/csrf`, `POST /auth/session` | PASS |
| Ogni altra rotta ha metadata di autorizzazione e una policy nota (`Session`, `Workspace`, `CatalogRead`, `CatalogCurator`, `AiConfigurationAdmin`); l'unica senza policy nominata è `DELETE /auth/session` | PASS |
| Nessuna rotta mappata fuori da `/api/v1` salvo OpenAPI (solo Development) | PASS |
| Anonimo → `401` con `Cache-Control: private, no-store` e nessun redirect su tutte le rotte private | PASS |
| Health, ready e csrf anonimi: `200`, senza versioni né stringhe di connessione | PASS |
| Principali senza la policy (membro senza grant, curatore, solo `AiConfigurationAdmin` senza workspace, senza accesso) → `403` su ogni rotta che la loro combinazione non consente (rotte curator-only e AiConfigurationAdmin-only incluse) | PASS |
| La coda curatore e l'elenco modelli admin sono raggiungibili dal principal giusto (non è un diniego generale) | PASS |
| Metodo non sicuro senza CSRF o con token errato → `400` | PASS (campione: upload, cancel) |
| Workspace pari: 10 letture e 12 scritture su scontrino confermato, bozza aperta, upload staging, originale, cattura nutrizionale di un altro workspace → `404` (mai `403`, mai la risorsa), 404 non cacheable; nessun upload di byte in uno staging altrui; liste/summary del pari senza ID dell'owner; stato dell'owner invariato | PASS |
| Originale e pagina di staging: `private, no-store`, `nosniff`, byte identici | PASS |

Copertura preesistente richiamata (non duplicata): cookie `Secure/HttpOnly/Lax/__Host-`, CSRF con token vecchio, origine/TLS e replay dopo logout (`IdentityHttpTests`); grant revocato effettivo senza nuovo login; isolamento A/B, proposte, mercato e fonti private (`CatalogProposalTests`, `MarketPriceTests`); revoca che ritira fonti e prezzi.

**Esito: nessuna perdita cross-tenant osservata, nessun finding critical/high nell'autorizzazione.**

## 2. Log e segreti

| Controllo | Esito |
|---|---|
| gitleaks (immagine pinnata della CI, `dir`, config del repo) sull'intero worktree | exit 0, `no leaks found` (7,96 MB) |
| File tracciati con nome da segreto (`*.pem`, `*.pfx`, `*.key`, `*.env`, dump) | Nessuno; solo SQL di schema (Quartz, invarianti T07) |
| Pattern `chiave/password/token = valore lungo` nei file tracciati | 0 corrispondenze |
| Indirizzi privati/identità nel repository | Solo subnet bridge Docker locali di default/smoke e `127.0.0.1` degli spike; nessun host o endpoint privato (Sparky non compare) |
| Chiamate di log nel backend | Solo esiti, conteggi, durate, tipo di eccezione; nessun testo scontrino, nome riga o output del modello; `EnableSensitiveDataLogging` assente; nessun `Console.Write` con dati |
| Output grezzo del provider | Non persistito (nessuna colonna/payload) |
| Configurazione | `appsettings.json` solo `Backend:ServiceName`; connessioni e password via file secret (`BBASKET_CONFIG_DIRECTORY`), `.local-dev/` ignorato |

Residuo documentato (R4 del runbook): un'eccezione DB non mappata viene registrata dal middleware con il messaggio Npgsql, che per violazioni di unicità può citare un valore di colonna; le violazioni note sono mappate a 4xx.

## 3. Conservazione

Politica nel runbook §7 (T04 §9 + ADR-06: originali senza TTL fino a cancellazione esplicita autorizzata). Verificato da test (`Originals_have_no_ttl_survive_void_and_sweep_and_purged_bytes_answer_404`): `void` lascia l'originale leggibile e identico; con mtime a −400 giorni lo sweep non tocca gli originali referenziati e rimuove soltanto gli orfani di uno staging annullato; dopo una purge manuale dei byte l'originale risponde `404` e `no-store` (prima `503 storage_unavailable`: **corretto**, `88675a0`). La cancellazione dei record e uno sweep schedulato non esistono: differiti con procedura operatore (R2, R3).

## 4. Backup e restore effettivi (Docker locale, provider AI fake)

Tooling: `deploy/local/Backup-Local.ps1`, `deploy/local/Restore-Local.ps1`, orchestratore ripetibile `tests/smoke/Invoke-RestoreDrill.ps1` con `tests/smoke/restore-drill.mjs`. Stack separato dallo stack privato in esecuzione: progetto `bbasket-t34-*`, porta 58491, subnet `172.30.254.0/24` (libera dopo `docker network inspect`), immagini `bbasket-t34-*`; lo stack `bbasket-nutrition-live-*` non è stato toccato.

Scenario (exit 0, `RESTORE DRILL PASS`, tutto automatico):

| Fase | Risultato |
|---|---|
| Sorgente | API costruita da `d4c0e45` (schema T28, 14 migrazioni; mancano `T30Nutrition` e `T31NutritionExtraction`) con PostgreSQL 18.7, nginx e Quartz |
| Seed sintetico | Curatore crea catena, negozio, prodotto e formato; owner e keeper (workspace distinti) autorizzano Price e confermano uno scontrino manuale con prodotto risolto → 2 osservazioni di mercato; owner carica e collega un originale (icona 192 px, sha256 verificato, `private, no-store`); owner **revoca Price**: sue fonti `PendingAuthorization`, mercato 1 osservazione, fonte keeper `Published` |
| Backup | Servizi fermati, `pg_dump` custom, tar di `receipt-storage` (2 oggetti: originale e derivato) e `data-protection` (key ring cifrato), `blobs.sha256`, manifest con hash, livello migrazione e conteggio di 68 tabelle |
| Distruzione | `down --volumes` del progetto sorgente; nessun volume residuo |
| Restore | Nuovo progetto: hash dei file del backup = manifest; init crea ruoli/schemi; `pg_restore --clean --exit-on-error`; **prima dell'avvio**: livello migrazione 14 uguale, conteggi di tutte le 68 tabelle uguali, 2/2 hash blob |
| Avvio con immagine corrente | `migrate` applica `T30Nutrition` e `T31NutritionExtraction` sui dati ripristinati (schema finale `20261201094047_T31NutritionExtraction`, 16 migrazioni) e rivaluta le fonti di prezzo |
| Verifica | Sessione dell'owner emessa **prima** del backup ancora valida (key ring e PFX ripristinati); autorizzazione Price owner ancora `false`, keeper `true`; stati delle fonti identici (nessuna fonte revocata riattivata, nemmeno dopo `migrate`/backfill); osservazioni di mercato = 1; originale scaricato con sha256 identico e `private, no-store`; altro workspace: `404` su originale e scontrino; readiness `200` |
| Pulizia | Progetti sorgente e ripristinato rimossi dallo script (container, volumi, rete); worktree e immagini temporanei rimossi |

Limiti dichiarati: la revoca avvenuta dopo lo snapshot non è ripristinabile automaticamente (R1, procedura di riconciliazione nel runbook §5); backup non cifrato dallo script (cifratura a carico dell'operatore); un solo tipo di fonte revocata (Price) in questa prova, Catalog/Alias/Nutrition sono coperti dai test di `CatalogProposalTests`/`CatalogRelinkTests`; nessun test su infrastruttura cloud.

## 5. Finding

| Severità | Finding | Stato |
|---|---|---|
| Critical/High | Nessuno | — |
| Media (R1) | Registro separato di revoche/purge (T04 §9) non implementato: il restore riporta autorizzazioni e fonti allo snapshot | Aperto, mitigato da procedura §5 del runbook (restore senza `-Start`, ripetizione delle revoche, backup prima di ogni purge) |
| Media (R2) | Nessun comando di purge di byte/record; purge manuale | Aperto, procedura §7 |
| Bassa (R3) | `--sweep-storage` non schedulato | Aperto, esecuzione operatore |
| Bassa | Originale purgato rispondeva `503` invece di `404` | **Corretto** `88675a0` con test |
| Bassa (R4) | Messaggio Npgsql di eccezioni non mappate nel log | Aperto, accettato (rete privata, livelli predefiniti) |
| Info (R5) | `415` prima dell'autenticazione su `PUT /receipt-uploads/{id}/pages/{n}` con content type non multipart | Accettato, nessun dato esposto |

## 6. Test eseguiti

| Comando | Ambiente | Exit | Esito |
|---|---|---|---|
| `t34-run.ps1 -Filter AuthorizationMatrixTests` (script locale su `dotnet test`) | .NET SDK locale, PostgreSQL 18.7 effimero | 0 | 5/5 |
| `run-tests.ps1 -Worktree … -Port 25434` (suite backend completa, 1 m 56 s) | idem | 0 | 334/334 (329 preesistenti + 5) |
| `docker run … gitleaks dir --config .gitleaks.toml --redact` | immagine CI pinnata | 0 | no leaks |
| `pwsh tests/smoke/Invoke-RestoreDrill.ps1 -PrivateRoot <privata> -SourceApiImage bbasket-t34-srcapi:d4c0e45 -SkipBuild` | Docker Desktop, fake AI, Node 26.13.0 | 0 | `RESTORE DRILL PASS` |

Osservazione operativa: Node 26 può usare l'archivio di sistema; se più CA locali condividono il subject `bBasket Local Dev CA` la verifica fallisce con `CERT_SIGNATURE_FAILURE`. Lo script del drill imposta `NODE_USE_SYSTEM_CA=0`.
