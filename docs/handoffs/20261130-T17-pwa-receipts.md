# Handoff M2-PWA / T17 / PWA scontrini

- Sessione padre M2, task [T17](../execution/tasks/M2.md#t17). 30 novembre 2026, circa 14:14 UTC. Worktree `bBasket-t17`, branch `codex/t17-pwa`, base `823c8bf`.
- Autore `receipt_ui`, subagente. Modello richiesto Sol/medium, modello ed effort effettivi non esposti. Nessuna delega. Metriche di consumo non disponibili.
- Lock T17 `src/frontend`, smoke browser e mapping minimo delle fonti T14 autorizzato dal coordinatore. Handoff da integrare in `docs/handoffs/20261130-T17-pwa-receipts.md`.
- R-02, R-04, R-08. R-03 per le verifiche di sessione e cache. Eccezione fake/manuale M2. Stato proposto REVIEW.
- Fonti consultate [API e UX](../spec/07-api-ui.md), [staging T13](../evidence/T13-receipts.md), [estrazione T14](../evidence/T14-extractor.md), [pubblicazione T16](../evidence/T16-revisions.md).

## Modifiche

- PWA Ionic e Angular per elenco personale paginato, editor manuale senza foto, fotocamera o file multipli con anteprima e riordino prima dello staging. Il caricamento mostra l'avanzamento per pagina, usa il digest dell'originale e può riprendere uno stage ancora aperto.
- Review con quadratura e anomalie prima delle altre righe, salvataggio versionato e conferma unica. Supporta attestazione di copertura, conferma con scostamento secondo il permesso server, decisioni duplicato, rielaborazione con confronto della bozza precedente, rettifica, annullamento e storico paginato.
- La scheda originale è affiancata e regolabile su desktop, in verticale su mobile. Selezionare una riga porta alla pagina e mette in evidenza i frammenti disponibili. I riquadri documentano posizioni stimate. Se il modello individua solo la sezione o la pagina, l'interfaccia mostra il testo e usa quella posizione senza disegnare riquadri dedotti. Selezionare un riquadro apre la riga. Lo spostamento non invia inferenze.
- `/extraction` restituisce `review.lineSources` per le righe correnti. Le nuove estrazioni conservano il collegamento tra gli ID logici e le fonti deduplicate nel riepilogo privato T14. I vecchi riepiloghi usano le associazioni del ledger se disponibili. Se si sono già perse in una modifica precedente a T17, il fallback resta a pagina. Nessuna migrazione. SDK generato dall'export Development di questa API.
- Bozze, file e URL `blob:` in memoria. Richieste same-origin `no-store`. Logout e `401` fanno chiudere le viste private, interrompono le richieste e rilasciano gli URL. Il service worker è limitato alla shell pubblica esistente.

## Verifiche

| Comando o prova | Exit | Esito |
|---|---:|---|
| `npm ci`, `npm run lint`, `npm run typecheck`, `npm run api:check` | 0 | Node 26.13.0, npm 11.20.0, zero vulnerabilità riportate dal restore iniziale. |
| `docker build -t bbasket-t17-api:local .` e `docker build -f deploy/local/Web.Dockerfile -t bbasket-t17-web:local .` | 0 | SDK .NET 10.0.404 e build PWA di produzione inclusa. |
| `dotnet test tests/bBasket.Api.Tests/bBasket.Api.Tests.csproj --filter 'FullyQualifiedName~ReceiptExtractionTests\|FullyQualifiedName~ReceiptPublicationTests\|FullyQualifiedName~ApiSmokeTests'` | 0 | 14 pass, zero fail e skip. PostgreSQL 18.7 isolato. L'estrazione compatta lega tre frammenti a una riga. La prova di modifica mantiene l'evidenza della riga corretta e filtra righe eliminate o nuove. |
| `node tests/smoke/receipt-browser.mjs …` | 0 | Chromium 159.0.8154.6, Playwright Core 1.65.1, Compose HTTPS con CA nel profilo NSS effimero. Desktop a 1280 px e touch emulato a 360 px. |
| `git diff --cached --check` | 0 | Diff verificato, evidenze e fixture sintetiche. |

### Criteri verificati

- PASS. Desktop manuale senza provider o foto, decisione Mantieni entrambi su duplicato, conferma normale, rettifica con scostamento e permesso server, lettura della revisione precedente, annullamento con storico conservato.
- PASS. Mobile emulato con input fotocamera presente, due file sintetici, anteprima, riordinamento verificato tramite digest del primo originale scaricato, elaborazione fake via Quartz, rielaborazione e confronto, attestazione della copertura e conferma. La prova di merge e scarto di un duplicato resta coperta dai test API T13.
- PASS. Desktop con pannelli regolabili, zoom, selezione dalla foto alla riga e aggiornamento del campo mentre restano evidenziati due frammenti collegati. Per provare la UI con il fake integrato, lo smoke aggiunge un payload di sola lettura sintetico e mostra un terzo frammento senza riquadro. La provenienza persistita è verificata separatamente nel test PostgreSQL.
- PASS. Workspace distinti, 404 per risorsa altrui, 403 per ruolo senza permesso, 401 dopo scadenza simulata. Lo smoke attende il service worker e verifica assenza di risorse private in Cache Storage, logout e revoca dell'URL `blob:`.

## Ripresa e limiti

- Valutare il diff e gli esiti dello [smoke browser](../../tests/smoke/receipt-browser.mjs). La [guida](../../src/frontend/README.md#smoke-browser-scontrini) spiega come ripeterlo su Compose HTTPS. Nessun dato reale nelle fixture.
- Il tentativo preliminare con la CA Windows si è fermato alla richiesta di fiducia. Un primo fixture browser ha usato un client Node privo della CA NSS e l'errore Playwright ha riportato gli header di una sessione sintetica. Le sessioni di prova sono state revocate e lo script finale usa fetch nel browser e registra solo il messaggio diagnostico breve. Il test finale usa una CA attendibile e verifica TLS.
- Il percorso 360 px usa un browser con viewport e touch emulati. La fotocamera fisica e il deployment PWA su smartphone richiedono un dispositivo raggiungibile e una CA attendibile. La prova live Sparky è di competenza del coordinatore e non è inclusa in queste evidenze. G2 non viene modificato.
- Il coordinatore integra il commit, verifica l'accettazione e aggiorna TASKBOARD e LATEST.
