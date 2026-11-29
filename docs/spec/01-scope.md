# 01 — Prodotto, confini e requisiti

## Visione
bBasket è un servizio consumer mobile-first per costruire conoscenza commerciale comune attraverso acquisti documentati. Scontrino = fonte probatoria; modello relazionale = base analitica. UI italiana, scontrini italiani ed EUR come perimetro di collaudo; schema estensibile con valuta esplicita, niente FX/conformità internazionale promessa. PWA installabile su desktop e smartphone. APK Android installabile direttamente su device in M6; iOS in futuro. Sviluppo locale con Docker e AI remota su Sparky; nessun deploy pubblico/VPS richiesto. Non è un OCR che salva Excel. L'AI assiste, il codice valida, l'utente conferma e il curatore approva i contributi globali.

| ID | Requisito | Risultato osservabile |
|---|---|---|
| R-01 | Solo Slice 01 | no funzionalità slice successive |
| R-02 | Frontend unico mobile-first | camera/file, review rapida responsive, tema chiaro/scuro, PWA installabile su smartphone e desktop, APK su Android reale in M6 |
| R-03 | Catalogo comune, dati personali isolati | A/B stessi ID globali, dati privati non accessibili reciprocamente |
| R-04 | Acquisizione robusta | foto ordinate immutabili, job persistenti, retry, manuale |
| R-05 | Identità commerciale | insegna/società/store distinti; marca, SKU, formato, GTIN opzionale |
| R-06 | Alias | riuso verificati senza LLM testuale; collisioni mai auto-confermate |
| R-07 | Tassonomia e versioni | categoria gerarchica, prodotto merceologico distinto, storico formato preservato |
| R-08 | Validazione | quantità/importi/sconti/IVA/pagamenti, audit e revisione |
| R-09 | Prezzi e spesa | storico personale e globale, condivisione automatica prezzi eleggibili previa autorizzazione generale, totali spesa per periodo/negozio, fonti private, normalizzazione comparabile |
| R-10 | Nutrizione | manuale/foto, versione opzionale condivisa se verificata |
| R-11 | AI specialistica | 4 specialisti, routing condizionale, selezione indipendente modello in pannello amministrativo e smoke/eval mirati |
| R-12 | Operabilità/sicurezza | deploy privato, backup restore, CI, autorizzazioni |
| R-13 | Continuità coding | board, handoff di tutti, evidenze, tracciabilità |
| R-14 | Evoluzione | ID stabili, API versionata, storage sostituibile, aggancio a lotti futuro |

## Attori e percorsi
Operatore autenticato acquisisce e conferma nel proprio workspace; curatore con grant globale esplicito approva soltanto proiezioni sanitizzate dei contributi autorizzati e conflitti, senza accesso generico ad acquisti privati altrui; possono coincidere ma autorizzazioni distinte. Identità private pre-provisionate, nessuna registrazione pubblica. Worker autorizzato per workspace del job. In test due workspace e attori, nessun selettore arbitrario tenant nel browser.
- U1 foto/upload → job → review → conferma → storico.
- U2 sconosciuto → candidato/proposta privata riutilizzabile → conferma acquisto anche prima dell'approvazione → approvazione bundle → collegamento/revisione espliciti quando necessari → fonte prezzo rivalutata → alias globale riutilizzato da altri.
- U3 formato mancante → arricchimento manuale verificato → prossimo acquisto con alias valido recupera formato/marca/merceologia senza nuovo intervento; cambiamento/ambiguità → review; retroattività esplicita solo per righe compatibili.
- U4 confronto merceologico fra marche/formati e negozi a parità di base.
- U5 nutrizione manuale/foto → review → approvazione.
- U6 AI non disponibile → manuale e retry.
- U7 rettifica/annullamento → revisione pubblicata atomica, bozza indipendente → ritiro/rivalutazione fonti prezzo.
- U8 spesa personale per periodo/negozio/valuta: dovuto, pagamenti, numero documenti; niente budget/forecast.

Must: R-01…14, quattro specialisti e selezione modelli admin, piccolo campione annotato per smoke, curatore rapido anche contestuale, manuale, lookup, tema chiaro/scuro, PWA installabile su browser compatibili e APK Android reale in M6. Should: eventuale benchmark comparativo, OCR di supporto, repair e tool calling solo se necessari per problema misurato; non bloccanti. Deferred: dispensa/lotti/scadenze/consumi, budget avanzato, liste intelligenti, account self-service, sync offline, notifiche, barcode camera (GTIN manuale ora), iOS/store release, moderazione comunitaria, incasso/pagamenti del servizio (non i tender degli scontrini), geolocalizzazione automatica, cloud pubblico.
Slice 02: Lot/StockMovement/PantryLocation referenzieranno identità di riga stabili, con lineage di split/merge e revisione d'origine; un acquisto non equivale a giacenza; scadenza del lotto. Cloud: identità e WorkspaceMembership, object storage, worker separabili, policy contributi e privacy. Desktop = web/PWA, non exe obbligatorio. Non implementare adesso.

## Gate futuro cloud (non parte della Slice 01)
Prima di accesso pubblico: ADR autenticazione/membership e ruoli, lifecycle account/export/delete, policy contribuzione e base giuridica/privacy (incluso rischio re-identificazione e aggregazione), moderation/abuse/rate limits, costi e capacity GPU/provider licensing, object storage/restore, osservabilità/incident response, signing/permissions/policy store Android/iOS. Non implementare adesso. Il catalogo globale non implica esposizione Internet o anonimato.

## Decisioni di prodotto approvate
La review mostra in priorità anomalie e articoli irrisolti, con conferma esplicita unica per lo scontrino valido (non obbligo di confermare tutte le righe). Originali scontrini conservati indefinitamente salvo cancellazione esplicita autorizzata; derivati/staging/raw tecnici hanno retention distinta. Catalogo: amministratore-curatore può approvare proposta e bundle contestualmente all'inserimento, senza doppia navigazione. Operatori ordinari non pubblicano nuove identità globali direttamente. Tassonomia seed essenziale, ampliamento AI come proposta verificata. Prezzi: opt-in generale revocabile, servizio pubblica automaticamente quelli validi/eleggibili, nessun click per prezzo. Admin AI distinto dal ruolo curator, selezione indipendente modelli disponibili dei quattro specialisti, nessuna credenziale esposta. U9: admin seleziona modello compatibile per uno specialista, nuova elaborazione usa configurazione versionata, le elaborazioni già avviate restano riproducibili. Test lean per rischio e primo verticale funzionante, non ridurre integrità/sicurezza.

Vision-first su Sparky con Qwen 3.5 candidato; layout eterogenei interpretati con contratto semantico comune, alias verificati per abbreviazioni; Quartz.NET per scheduling persistente (02/05/09).
