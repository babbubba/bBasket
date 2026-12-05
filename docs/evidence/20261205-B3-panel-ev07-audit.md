# Evidenza 2026-12-05 — pannello OpenRouter/ZDR, EV07 e audit delle conferme (stack reale isolato)

Solo dati sintetici. Nessuna chiamata a OpenRouter o Sparky con dati reali, nessuna spesa. Stack: Compose isolato `bbasket-b3panel` (provider AI Fake, account sintetico con `AiConfigurationAdmin`, PostgreSQL 18.7), immagini compilate dal branch di consolidamento (API e web `b3final`), browser Chrome reale pilotato con Playwright (certificato di prova della CA locale, SPKI del certificato; nessuna verifica TLS disattivata altrove). Gli script sono usa e getta e non sono nel repository.

## Cosa è stato verificato

| Verifica | Esito | Dettaglio |
|---|---|---|
| Pannello Provider → OpenRouter, stato iniziale | PASS | modalità protetta, `data_collection: deny`, `zdr: true`, sorgente `default`; nessun avviso |
| Passaggio a permissiva senza conferma | PASS | avviso sulle conseguenze visibile, salvataggio bloccato dal client, nessuna `PUT` inviata |
| Passaggio a permissiva con conferma e chiave sintetica | PASS | `PUT` con `dataMode: permissive`, `acknowledgeDataMode: true`, `apiKeyAction: replace`; API: `allow`, `zdr: false`, sorgente `database`; la chiave non compare mai nella risposta |
| Persistenza | PASS | dopo ricarica la modalità è permissiva e non richiede nuova conferma; dopo `docker restart` dell'API restano modalità e presenza della chiave (`apiKeyUnreadable: false`) |
| Test di connessione | PASS | risponde con esito e latenza, senza corpo remoto (chiave sintetica: nessun costo) |
| Ritorno a protetta | PASS | senza conferma; ripristino al deploy → protetta, sorgente `default`; Sparky senza policy (`dataPolicy: null`) |
| Mobile 375 px tema chiaro, desktop tema scuro | PASS | nessun overflow orizzontale; viste a schermo controllate |
| Dashboard consumi con righe di ledger sintetiche (inserite via SQL) | PASS | policy «Permissiva»/«Protetta»/«—» per riga; il rifiuto `NoCompliantEndpoint` mostra «Nessun endpoint conforme alla policy dati», mai il codice grezzo; desktop scuro e mobile chiaro |
| Upgrade in place dello stack esistente alle immagini finali | PASS | migrazioni fino a `20261205011424_AttestationAudit` applicate su un database con righe esistenti, righe e configurazione intatte |
| EV07 + audit end-to-end (API reale, DB reale) | PASS | scontrino manuale sintetico, righe forzate a `Unverified`/`Conflict` via SQL; badge «Importo da verificare»; «Confermo l'importo» invia `If-Match`, `Idempotency-Key`, token CSRF; riga `Attested`; una riga di audit per conferma con attore, istante, riga, versione bozza e decisione, `revision_id` nullo; alla conferma dello scontrino entrambe le righe collegate alla revisione pubblicata, righe pubblicate `Attested` |

## Limiti dichiarati (non eseguito)

- **Nessuna chiamata live OpenRouter/Sparky, nessuna assegnazione di specialisti a modelli OpenRouter, nessun avviso ZDR del pannello Specialisti**: servono una chiave valida e il catalogo raggiungibile (con la chiave sintetica il catalogo risponde non autorizzato). La policy effettivamente inviata e registrata nel ledger è coperta dai test automatici (corpo reale della richiesta con stub HTTP), non da una chiamata reale. Le righe del ledger mostrate in dashboard sono state inserite a mano.
- **La visualizzazione dell'errore di job sullo scontrino (`NoCompliantEndpoint`) non è stata provata in browser**; è coperta dai test (OR10) e dalle etichette della pagina.
- **Lo stato `Unverified`/`Conflict` delle righe è stato forzato via SQL**: il provider Fake non produce stati di associazione. La produzione di tali stati dalla pipeline reale è materia della sessione Opus (ADR-36).
- Nessun test con screen reader e nessun telefono fisico.
- Browser pane dell'app non usato per lo stack HTTPS (non si fida della CA locale): usato Chrome reale con pin SPKI.
