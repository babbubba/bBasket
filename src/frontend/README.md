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

`openapi/auth-bootstrap.json` materializza le rotte web di T04 mentre T08 definisce i DTO e produce il documento canonico. `GET /openapi/v1.json` è l'export v1 predisposto da T05. Il client SDK Fetch sotto `src/app/api/generated` si rigenera con `npm run api:generate`. La verifica di deriva è `npm run api:check`. Per la sostituzione con il documento canonico esportato localmente:

```powershell
npm run api:generate -- <percorso-locale-openapi-v1.json>
npm run api:check -- <percorso-locale-openapi-v1.json>
```

L'override transitorio di `js-yaml` alla 4.3.2 protegge la dipendenza di sviluppo del parser OpenAPI; rimuoverlo quando il generatore adotta una versione corretta del parser. [Avviso del maintainer](https://github.com/nodeca/js-yaml/security/advisories/GHSA-2883-xcg3-v3hh).

## Accesso web

Cookie Identity gestito dal browser, richieste same-origin senza cache, e token CSRF in memoria per la singola mutazione. Il token viene richiesto con il principal corrente prima di inviare login o logout. L'interfaccia ripristina la sessione da `/auth/me`, ammette capability globali anche con workspace nullo e scarta risposte di sessione superate. Il logout svuota lo stato privato all'avvio e offre un nuovo tentativo se il server non conferma la revoca. Solo la preferenza del tema è persistita nel browser.
