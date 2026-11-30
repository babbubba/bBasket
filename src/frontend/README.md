# bBasket web

Angular e Ionic in italiano. La build di produzione è una PWA installabile con il service worker limitato a HTML della shell, bundle, CSS, manifest e icone. Le API e i documenti OpenAPI restano fuori dalla cache e dal fallback di navigazione.

## Sviluppo

Usare Node 26.13.0 e npm 11.20.0 dalla matrice T04. Da questa cartella eseguire:

```powershell
npm ci
npm run lint
npm run typecheck
npm run api:check
npm run build
```

`npm start` avvia il dev server Angular. Per l'accesso affiancare il backend T08 tramite un proxy di sviluppo locale o il gateway HTTPS same-origin. Il dev server lascia il service worker disabilitato. Il gateway serve i file da `dist/bbasket/browser`, instrada `/api/v1` al backend e serve `index.html` per le rotte della shell `/` e `/accedi`. Le API espongono i propri status ed header, compreso `Cache-Control: private, no-store` per i dati privati. L'installabilità si verifica con la build di produzione servita via HTTPS o loopback.

## Generazione del client

`openapi/api-v1.json` è l'export effettivo di `GET /openapi/v1.json` dall'API eseguita in Development. Aggiornare il file da un'istanza di sviluppo locale quando cambia il contratto, poi rigenerare il client SDK Fetch e verificarne la corrispondenza.

```powershell
npm run api:generate
npm run api:check
```

L'override transitorio di `js-yaml` alla 4.3.2 protegge la dipendenza di sviluppo del parser OpenAPI; rimuoverlo quando il generatore adotta una versione corretta del parser. [Avviso del maintainer](https://github.com/nodeca/js-yaml/security/advisories/GHSA-2883-xcg3-v3hh).

## Accesso web

Cookie Identity gestito dal browser, richieste same-origin senza cache e token CSRF in memoria per la singola mutazione. L'interfaccia ripristina la sessione da `/auth/me`, ammette capability globali anche con workspace nullo e scarta risposte di sessione superate. Il logout svuota lo stato privato all'avvio e offre un nuovo tentativo se il server non conferma la revoca. Una risposta `401` nell'area scontrini chiude la vista privata, interrompe le richieste e revoca le anteprime locali. Solo la preferenza del tema è persistita nel browser.

## Smoke browser scontrini

Usare lo stack Compose in HTTPS, con l'override `tests/smoke/compose.fake.yaml` e la CA locale attendibile per Chrome. Provisionare due utenti sintetici in workspace distinti seguendo la guida di avvio locale. Assegnare `ConfirmReceiptDiscrepancy` al primo utente nel campo `capabilities` del JSON. Installare `playwright-core@1.65.1` fuori dal repository. Dalla radice eseguire lo script con l'origin, i due file account privati e il percorso di `playwright-core/index.mjs`.

```powershell
$env:BBASKET_SMOKE_CHROME_CHANNEL = 'chrome'
node tests/smoke/receipt-browser.mjs 'https://localhost:8443' $AccountA $AccountB $PlaywrightModule
```

Il percorso mobile usa Chrome con viewport 360 px e input tattile emulato. Lo script crea PNG sintetici nel browser, usa il file picker e verifica la presenza dell'input per la fotocamera. [Avvio locale](../../deploy/local/README.md)
