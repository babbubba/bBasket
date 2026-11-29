# bBasket — istruzioni permanenti per coding agent

Baseline 3.3 — consolidata | Slice 01. Questo file governa il lavoro, non autorizza da solo l'implementazione.

## Startup obbligatorio per coordinatore e subagenti
1. Verificare repository, branch, git status --short, commit e modifiche altrui; non resettare il lavoro esistente.
2. Leggere docs/INDEX.md, docs/execution/TASKBOARD.md, docs/handoffs/LATEST.md; caricare solo specifiche e ADR relative ai task assegnati. Cercare per ID requisito/task, non rileggere tutta la documentazione.
3. Verificare prerequisiti, gate, ownership, criteri di accettazione e evidenze. Prima di scrivere il coordinatore assegna owner e registra IN_PROGRESS. I subagenti non modificano la board condivisa.
4. Il prompt operativo autorizza l'esecuzione per milestone e i permessi Git/hardware; le decisioni funzionali in ADR sono già approvate. Non richiedere nuovamente approvazione per scelte tecniche reversibili entro i vincoli. Fermarsi davanti a blocker reale, modifica sostanziale di scope/architettura/sicurezza, operazione non autorizzata o gate FAIL/BLOCKED. Se il prompt autorizza solo analisi, niente codice produttivo. Non superare un gate bloccante. M0 ammette analisi, contratti e spike isolati autorizzati. M1 richiede G0a+G0b PASS, oppure G0a PASS e eccezione fake/manuale esplicita con stop prima di G2. Gate canonici in docs/spec/08-quality-release.md.

## Invarianti
- Solo Slice 01: scontrini, catalogo globale, alias, tassonomia, nutrizione opzionale, storico personale e mercato condiviso. No dispensa, scadenze, account pubblici, billing, offline sync, store release.
- .NET 10 LTS, PostgreSQL, EF Core/Npgsql, Angular standalone/Signals + Ionic + Capacitor, modular monolith, API versionata, job persistenti, storage sostituibile. Verificare versioni in M0.
- Prodotti, formati, negozi, categorie, alias verificati, nutrizione verificata e osservazioni di mercato sono globali, senza WorkspaceId proprietario. Scontrini, immagini, acquisti e provenienza dei contributi privati. AI non scrive catalogo direttamente; alias verificati recuperano anche il formato già arricchito se valido e non in conflitto. Nessun aggiornamento silenzioso delle revisioni. Proposte/fonti private, pubblicazione curata e autorizzata; revisione pubblicata separata da bozza; ledger economico canonico senza doppio conteggio.
- Un harness AI con specialisti indipendenti, routing deterministico e lookup esatti prima del matching AI. No agenti runtime autonomi; MAF/tool calling opzionali solo dopo spike.
- Nessun segreto, endpoint privato, foto reale, raw output sensibile nei commit, fixture o log. Niente inferenza cloud automatica. App sperimentale esclusivamente in ambiente privato protetto con autenticazione reale e autorizzazioni per principal; VPN non equivale a identità.
- Locale Docker, Sparky remoto, Identity con account pre-provisionati, APK Android installabile, Ionic tema chiaro/scuro, review rapida per anomalie, catalog approval contestuale per curatore autorizzato, prezzo automatico con opt-in generale. Originali conservati senza TTL salvo cancellazione esplicita. Pannello admin AI con modelli per specialista da allowlist server-side, niente secret/URL editabili.
- Primo verticale funzionante prima possibile. Test mirati al rischio, niente suite esaustive/benchmark comparativi obbligatori o copertura numerica; proteggere ledger, isolamento, idempotenza, storia, prezzi condivisi e live smoke. ADR e approvazione solo per cambi sostanziali di requisiti.
- Git: main stabile, dev integrazione, feature branch da dev. Il branch documentale non è branch di sviluppo; integrare baseline solo con autorizzazione esplicita. Nessun force push.

## Chiusura obbligatoria di ogni sessione e subtask
- Eseguire i test pertinenti; registrare comandi, exit code, risultati effettivi, file/evidenze, test omessi e motivi.
- **Ogni subagente**, anche bloccato/interrotto/senza modifiche, scrive un handoff individuale con docs/handoffs/TEMPLATE.md prima di terminare. Il coordinatore verifica, integra e aggiorna TASKBOARD e LATEST. Un handoff non vale come accettazione.
- DONE soltanto con criteri verificati; non segnare gate approvati senza evidenza/approvazione. Segnalare branch, commit/diff, cambiamenti non committati, rischi, next step.
- Non committare/pushare/mergiare/rilasciare/deployare se non autorizzato; non sovrascrivere modifiche altrui. Vedi docs/execution/WORKFLOW.md.
