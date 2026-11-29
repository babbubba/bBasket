# 01 — Prodotto, confini e requisiti

## Visione
bBasket è un servizio consumer mobile-first per costruire conoscenza commerciale comune attraverso acquisti documentati. Scontrino = fonte probatoria; modello relazionale = base analitica. UI italiana, scontrini italiani ed EUR come perimetro di collaudo; schema estensibile con valuta esplicita, niente FX/conformità internazionale promessa. Web desktop/PWA e Android debug; iOS in futuro. Non è un OCR che salva Excel. L'AI assiste, il codice valida, l'utente conferma e il curatore approva i contributi globali.

| ID | Requisito | Risultato osservabile |
|---|---|---|
| R-01 | Solo Slice 01 | no funzionalità slice successive |
| R-02 | Frontend unico mobile-first | camera/file, review responsive, Android debug su device e desktop |
| R-03 | Catalogo comune, dati personali isolati | A/B stessi ID globali, dati privati non accessibili reciprocamente |
| R-04 | Acquisizione robusta | foto ordinate immutabili, job persistenti, retry, manuale |
| R-05 | Identità commerciale | insegna/società/store distinti; marca, SKU, formato, GTIN opzionale |
| R-06 | Alias | riuso verificati senza LLM testuale; collisioni mai auto-confermate |
| R-07 | Tassonomia e versioni | categoria gerarchica, prodotto merceologico distinto, storico formato preservato |
| R-08 | Validazione | quantità/importi/sconti/IVA/pagamenti, audit e revisione |
| R-09 | Prezzi e spesa | storico personale e globale, totali spesa per periodo/negozio, fonti private, normalizzazione comparabile |
| R-10 | Nutrizione | manuale/foto, versione opzionale condivisa se verificata |
| R-11 | AI specialistica | 4 specialisti e benchmark indipendenti, routing condizionale |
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

Must: R-01…14, quattro specialisti, dataset annotato, curatore minimo, manuale, lookup, web/Android spike. Should: repair mirato e tool calling solo dopo benchmark; PWA installabile se supportata. Deferred: dispensa/lotti/scadenze/consumi, budget avanzato, liste intelligenti, account self-service, sync offline, notifiche, barcode camera (GTIN manuale ora), iOS/store release, moderazione comunitaria, incasso/pagamenti del servizio (non i tender degli scontrini), geolocalizzazione automatica, cloud pubblico.
Slice 02: Lot/StockMovement/PantryLocation referenzieranno identità di riga stabili, con lineage di split/merge e revisione d'origine; un acquisto non equivale a giacenza; scadenza del lotto. Cloud: identità e WorkspaceMembership, object storage, worker separabili, policy contributi e privacy. Desktop = web/PWA, non exe obbligatorio. Non implementare adesso.

## Gate futuro cloud (non parte della Slice 01)
Prima di accesso pubblico: ADR autenticazione/membership e ruoli, lifecycle account/export/delete, policy contribuzione e base giuridica/privacy (incluso rischio re-identificazione e aggregazione), moderation/abuse/rate limits, costi e capacity GPU/provider licensing, object storage/restore, osservabilità/incident response, signing/permissions/policy store Android/iOS. Non implementare adesso. Il catalogo globale non implica esposizione Internet o anonimato.
