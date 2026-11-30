# Identity e provisioning privato

La PWA e `/api/v1` condividono l'origin HTTPS configurata. Il reverse proxy preserva `Host`, sostituisce le intestazioni forwarded ricevute dal client e inoltra `X-Forwarded-Proto` e `X-Forwarded-For` al backend. Esporre soltanto il proxy sulla rete privata del pilota. In accesso diretto usare Kestrel con HTTPS e un certificato fidato dal client.

## Configurazione runtime

| Variabile | Valore |
|---|---|
| `ConnectionStrings__Basket` | Connessione PostgreSQL configurata in privato, dopo le migrazioni iniziali. |
| `Auth__PublicOrigin` | Origin esatta HTTPS, per esempio `https://basket.test`, senza percorso o query. |
| `Auth__DataProtection__KeyDirectory` | Directory assoluta e scrivibile per il key ring. In Docker, montare un volume persistente con accesso per l'utente del container. |
| `Auth__DataProtection__CertificatePath` | Percorso assoluto di un PFX RSA con chiave privata, montato in sola lettura. Usare un certificato dedicato alla cifratura del key ring. |
| `Auth__DataProtection__CertificatePassword` | Password PFX dal canale privato di configurazione. |
| `Auth__TrustedProxyAddresses__0`, `__1`, … | Indirizzi IP dei proxy immediatamente a monte. Lasciare vuoto per HTTPS diretto. |

Archiviare PFX e password separatamente dal key ring. Conservare il PFX necessario a decifrare il ring per tutti i ripristini che devono mantenere le sessioni. Proteggere i mount con permessi del sistema operativo e mai includere password, PFX, ring o configurazione di connessione in Git. Un reset intenzionale del key ring invalida le sessioni esistenti.

`GET /api/v1/health` verifica che il processo risponda. `GET /api/v1/ready` restituisce `503` quando la configurazione Identity è assente o PostgreSQL è irraggiungibile. In assenza della configurazione protetta i percorsi privati restituiscono `503`.

## Creare un account

Applicare le migrazioni con il ruolo di migrazione. Preparare un file JSON privato a lettura limitata all'operatore e al processo di provisioning. Impostare una password di almeno 12 caratteri conforme a Identity. L'indirizzo è il nome di login. Usare un UUID assegnato al workspace. `workspaceName` serve per un workspace nuovo.

```json
{
  "email": "operator@example.invalid",
  "password": "<enter privately>",
  "workspaceId": "<workspace UUID>",
  "workspaceName": "<workspace name>",
  "capabilities": []
}
```

Eseguire il backend in modalità one-shot dal canale amministrativo locale. Impostare `$privateAccountConfig` al percorso assoluto del file. Il comando usa l'ambiente privato di connessione a PostgreSQL.

```powershell
dotnet bBasket.Api.dll --provision-account $privateAccountConfig
```

Per Docker usare lo stesso entrypoint con argomenti `--provision-account /run/secrets/bbasket-account.json`, file montato in sola lettura e variabile `ConnectionStrings__Basket` iniettata dal canale privato. Il comando stampa l'esito e termina. Usare system account e ruolo DB autorizzati al provisioning. Eliminare il file temporaneo dopo il successo secondo la policy locale dei segreti. Un account già esistente causa un errore senza aggiornamenti.

I grant ammessi sono `CatalogCurator`, `AiConfigurationAdmin` e `ConfirmReceiptDiscrepancy`. Per un account solo amministrativo o curatore con accesso globale usare `workspaceId: null` e assegnare esplicitamente il grant globale necessario. `ConfirmReceiptDiscrepancy` richiede membership attiva. Il login restituisce un cookie non persistente, valido fino a otto ore. Il client acquisisce il token CSRF prima di accedere e ne acquisisce uno nuovo quando cambia il principal. Il logout, incluso quello da un secondo browser dello stesso account, revoca le sessioni esistenti tramite lo security stamp.

La disabilitazione di account, membership o grant con procedura amministrativa autorizzata ha effetto dalla richiesta HTTP successiva. Per riattivare un account disabilitato ruotare prima lo security stamp con `UserManager.UpdateSecurityStampAsync`, così i cookie precedenti restano inutilizzabili. Il reset password usa gli strumenti di Identity attraverso il canale privato. Il provisioning one-shot crea account nuovi.

## Contratto per la revisione del curatore

La futura coda `/api/v1/catalog/proposal-bundles/{id}` usa `BasketPolicies.CatalogCurator` e proietta solo proposte inviate, con autorizzazione attiva del proprietario per ogni tipo. Il DTO di revisione ha `bundleId`, `proposalId`, `targetType`, `status`, `version`, l'eventuale `expectedGlobalVersion`, campi commerciali tipizzati e indicatori di evidenza sanitizzati. Per campi commerciali sono ammessi dati come denominazione, identificatori commerciali, formato, riferimenti globali e valori nutrizionali dichiarati, secondo il tipo e l'autorizzazione. Gli indicatori usano codici definiti dal server. Evidenza insufficiente richiede integrazione al proprietario.

La proiezione esclude workspace e principal di origine, ID di receipt o fonte, note libere, immagini, testo integrale, importi di acquisto e timestamp di acquisto. Il curatore opera sul bundle autorizzato con versione attesa come proprio principal. L'accesso a un bundle non conferisce accesso al workspace, alle foto o al percorso di review del proprietario. T23/T24 congelano il dettaglio per tipo e implementano la proiezione.
