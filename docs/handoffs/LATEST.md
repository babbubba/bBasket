# Ultimo checkpoint — demo aggiornata con GEO e sospensione dei prezzi (2026-12-10, notte)

- **In `dev` (`fc74672`, CI verde):** PR #3, #5, #6 (dipendenze: l'immagine API non si costruiva per `NU1902`) e #4 (pubblicazione automatica dei prezzi sospesa).
- **Demo `bbasket_dev` ridistribuita** da Portainer a `fc74672`. Prima: backup fresco `bbasket_dev-20261210-pre-geo-deploy` e immagini conservate come `bbasket-api:pre-geo` / `bbasket-web:pre-geo`. Copia cifrata del 2026-12-08 portata fuori da bStation dal committente, passphrase salvata; rispetto a quella copia mancano solo le 90 diagnostiche scadute (TTL 72 h).
- **Controlli senza AI superati:** `/api/v1/ready` 200 e UI 200; 30 migrazioni; conteggi di riga invariati salvo le due migrazioni e la nuova tabella vuota `receipt_page_geometries`; originali identici per hash; `PricePublication__TrustExtractedAmounts=false` su `api` e `migrate`; 0 prezzi condivisi; nessun errore nei log di `api`.
- **Resta al committente:** aprire nel browser uno scontrino esistente e il suo originale. Il collaudo con AI (a pagamento) richiede autorizzazione.
- **Correzioni R1/R2/R3:** [review](../reviews/20261210-GEO-INT-integrity-fix-review.md) (su `feature/geo-int-refiner`) **REQUEST CHANGES**: nuovi doppi conteggi segnalati (M1) e casi residui; correzioni in corso, non unite. La sospensione dei prezzi resta.

---

# Ultimo checkpoint — decisioni confermate, ripresa delle correzioni (2026-12-10 notte)

- **Decisioni del committente:** il WIP G1/G2 non va completato (branch conservato); con la pubblicazione sospesa le righe con sconto non si condividono; addendum ADR-36 approvato.
- **In `dev`:** GEO (PR #3) e test di regressione (PR #5).
- **PR aperte:** [#6](https://github.com/babbubba/bBasket/pull/6) (su `dev` l'immagine API non si costruisce per `NU1902`: bump 10.0.16 e controllo in CI) e [#4](https://github.com/babbubba/bBasket/pull/4) (blocco della pubblicazione, in ri-review).
- **Branch non finiti:** `feature/geo-int-overlap` (R2 pushato, da rivedere); `feature/geo-int-refiner` (R3/R1 a metà, non committato).
- **Demo:** non aggiornata; serve la PR #6 e il backup cifrato fuori da bStation (committente).
- **Limite d'uso:** i subagenti si sono interrotti due volte; ora uno alla volta.

---

# Checkpoint precedente — GEO in `dev`, correzioni di integrità in corso (2026-12-09, 04:00)

- **Fatto:** PR #3 unita in `dev` con merge commit `cc17bd2`, [CI verde](https://github.com/babbubba/bBasket/actions/runs/48198751011); `dev` locale di bStation avanzato senza riscritture, branch di recupero intatti, `main` invariato.
- **In corso (subagenti, branch non ancora uniti):** `feature/geo-int-tests` (sonde diventate test in CI), `feature/geo-int-publication-hold` (pubblicazione dei prezzi solo da importi inseriti o attestati, default di deploy), `feature/geo-int-overlap` e poi `feature/geo-int-refiner` (R2, poi R3/R1).
- **Piano:** [GEO-INT-PLAN](../execution/GEO-INT-PLAN.md). Il WIP G1/G2 non va completato (reintroduce B4 e S4): serve la conferma del committente (Q1). Nessun branch va cancellato.
- **Demo:** non aggiornata. Attende la copia del backup cifrato fuori da bStation e la passphrase salvata dal committente; la copia del 2026-12-08 risulta ancora attuale (stessi conteggi di riga). Nella demo: 0 prezzi condivisi, opt-in prezzi attivo.
- **Vietato senza autorizzazione:** release, `main`, chiamate AI a pagamento.
- **Epic OR (aggiornamento 2026-12-10, esecuzione pianificata):** integrata in `dev` la chiusura di OR05 (branch `docs/or05-close`, verifica in browser su API simulata di ricerca, filtri, prezzi, selezione e salvataggio dei modelli; [handoff](20261208-OR05-catalog-browser.md); nessuna modifica al codice). OR01–OR07, OR09, OR10, OR12 DONE; OR11 in REVIEW (accettazione del committente). **OR08 e i gate OR-G2/G3/G4 restano BLOCKED**: lo smoke live richiede una chiave OpenRouter dedicata con limite e un'autorizzazione scritta di spesa (modelli, MaxCalls, MaxSpendUsd) — [handoff OR08](20261202-OR08-liveprep.md). Nessun altro task OR eseguibile senza quell'autorizzazione.

---

# Checkpoint precedente — PR #3 (GEO senza G1/G2) al gate di approvazione (2026-12-08 notte)

Branch `integration/geo-safe`, [PR #3](https://github.com/babbubba/bBasket/pull/3) pronta per la decisione del committente. Verifiche, sicurezza, backup e restore drill fatti; **integrità degli importi: MERGEABLE WITH RESIDUALS**, completa sui casi sintetici ([report](../reviews/20261208-GEO-consolidated-amount-integrity.md)): nessun caso economicamente peggiore di `dev`, bloccanti B1–B4 di G1/G2 rimossi. [Handoff](20261208-GEO-consolidation-coordinator.md), [piano di deploy, residui e G1/G2](../execution/GEO-NEXT-PLAN.md). Nessun merge né deploy.

**Attenzione:** R1, R2 e R3 (importo della riga vicina approvato, riga contata due volte) esistono già nel codice precedente a GEO, quindi **anche nella demo di oggi**. Il revisore chiede di correggerli prima di affidarsi alla pubblicazione automatica dei prezzi (task GEO-INT).

---

# Checkpoint precedente — GEO messo al sicuro su GitHub; `origin/dev` ancora a prima di GEO (2026-12-08)

**Stato Git** ([handoff](20261208-GEO-recovery-coordinator.md)):

- `origin/dev` = `bcaa78d` (contratti GEO-UX), invariato. `main` = `948cf78` (v0.1.0-beta.3).
- `feature/geo-checkpoint-20261208`: tutto il `dev` locale di bStation (`201b5f6`, GEO-G0/G3/G4/G4b/G4c/G5/UX e G1/G2) più questo checkpoint.
- `feature/geo-rows-fix` (`b43500a`): correzione G1/G2 interrotta, **WIP non verificato**, più le sonde delle review in `docs/reviews/20261207-GEO-probes/`.
- `fix/geo-g1g2-rollback` (`e75d517`): candidato che toglie allineamento e unione di G1/G2 e tiene il rilevatore di righe usato da G5. Non unito.

**Verificato il 2026-12-08 su `201b5f6`:** build Release `-warnaserror` ok; suite con PostgreSQL 1342/1342; frontend lint, typecheck, api:check, build ok; npm audit (soglia high) e restore NuGet bloccato ok; gitleaks ok; smoke Compose HTTPS PASS (prima esecuzione su bStation, con tag immagine separati: la demo non è stata toccata).

**Non a posto:**

- **G1/G2:** i casi della [review di integrità](../reviews/20261207-GEO-G1-G2-integrity-review.md) si riproducono sul codice attuale, compresi importi `Verified` sulla riga vicina.
- **WIP G1/G2:** unito a `dev` compila ma ha 8 test falliti su 1382; non tocca `ReceiptExtractionTiles` (B4, S4, S6 non iniziati).
- **Revert di G1/G2:** il revert completo del merge `92f774e` non compila (G5 usa `PrintedRowModel`). Quello parziale passa 1308/1308.
- **G4c:** la ri-verifica di sicurezza indipendente si è fermata sul limite d'uso, senza esito.
- **Demo `bbasket_dev`:** esegue ancora la build precedente a GEO. Nessuna parte di GEO è stata provata dal vivo.

**Prossimi passi, in ordine:**

1. Decidere come portare GEO su `origin/dev`. Raccomandato: unire `fix/geo-g1g2-rollback` e questo checkpoint in `dev`, push, CI verde.
2. Ri-verifica di sicurezza di G4c (sonda salvata); poi chiudere G4 e G5.
3. Ridistribuire la demo (previa autorizzazione e dump): due migrazioni additive, `GeoPageGeometry` e `GeoPageSpacePin`; normalizzazione attiva di default. Collaudo su scontrini reali di revisione compatta, sconti collegati e immagine normalizzata.
4. Rifare G1/G2 su un branch da `dev`, partendo dal WIP: 8 test, B4/S4/S6, sonde, nuova review di integrità.
5. Backlog: UX-CR1, EV-TOT1, CAT-N1. Bloccati invariati: G6/T03/T35 (telefono), OR-G2–G4 e OR08 (chiave e autorizzazione).

**Fuori da Git, solo su bStation:** database, blob e key ring della demo, `~/.local/share/bbasket/` (backup ed evidenze private, restore mai provato), ref `refs/checkpoints/recovery-20261201/*`.

---

# Checkpoint precedente — OR12 chiuso: reasoning per specialista, prova Qwen3.8 Flash, pagamento conservato

**OR12 (2026-12-07, su `dev` `87cad9f`, pushato; demo aggiornata):** corretta la regressione della revisione AI 6 ([report](../evidence/20261207-OR-extractor-regression.md)). Causa: su OpenRouter il ragionamento di `qwen/qwen3.8-flash` era attivo di default e consumava tutti i 4096 token del contratto. Interventi P1–P7 approvati:

- **Reasoning e budget per specialista:** versionati nella revisione AI (`Off`/`Effort`/`Budget`/`ModelDefault`; `null` = revisione precedente, Sparky invariato). Validati contro le capacità del catalogo e inviati come `reasoning` nel body.
- **Esiti distinti:** `ReasoningBudgetExhausted`, `ExtractionTruncated`, `InvalidOutput`, `ProviderFailure`, `NoCompliantEndpoint`; bozza `Failed` quando non si legge nulla (nessuna riga di revisione vuota), `Incomplete` con banner, gate `NoLinesExtracted`.
- **Anteprima di rielaborazione:** `GET /receipts/{id}/reprocess-preview`.
- **Verifica del contratto:** `POST /admin/ai/models/verify-contract`, distinta dal controllo di raggiungibilità.
- **Ledger:** budget, reasoning richiesto e token utili misurati o derivati (migrazione additiva `AiReasoningTelemetry`).
- **Preflight ZDR:** in modalità protetta blocca solo su esito certo.
- **UI:** pannello Admin AI e colonne dei consumi.

Lavoro e verifiche:

- **Subagenti e review:** B1 e B2 (backend), F1 e F2 (frontend), ciascuno con review indipendente e correzioni ([B1](20261207-B1-reasoning-budget.md), [B2](20261207-B2-failure-states.md), [F1](20261207-F1-receipt-failure-ui.md), [F2](20261207-F2-admin-ai-reasoning-ui.md)).
- **Test:** suite 1222/1222; frontend lint, typecheck, build e api:check verdi.
- **Deploy demo:** immagini ricostruite, redeploy Portainer, migrazione applicata e dati intatti; diagnostica attiva in `ai.env` (72 h). Prima del deploy, dump privato `bbasket_dev-20261207-predeploy-reasoning`; baseline e immagini `:baseline-20261207` intatte.

**Prova controllata** ([evidenza](../evidence/20261207-OR-reasoning-controlled-test.md)), solo su scontrino **sintetico**, perché qwen3.8-flash non ha endpoint ZDR e la demo è in policy permissiva:

- **Rev. 7:** qwen3.8-flash, reasoning `Off`, 4096. Risultato 9/9 articoli, totale esatto, 0 token di reasoning, `stop`, 9,6 s, 0,00093 USD.
- **Confronto con Sparky (rev. 8) sullo stesso input:** 11 righe, due importi mancanti, 23 s.
- **Configurazione attiva:** rev. 9, uguale alla 7.
- **Spesa sperimentale:** circa 0,004 USD su 0,05.

**Rischi e aperti:**

- **Privacy:** con policy permissiva gli scontrini reali della demo vanno ad Alibaba senza ZDR. È una scelta dell'amministratore, da confermare; con policy protetta qwen3.8-flash fallisce con `NoCompliantEndpoint`.
- **Account OpenRouter:** passi lato account (ZDR per gruppo, Safety Retention off, guardrail) nell'handoff B1.
- **Etichetta:** nell'anteprima, Sparky appare come «non specificato» invece di «impostazione del deploy».
- **Pagamento scartato:** il pagamento uguale al totale viene scartato (`TokenAlreadyUsed`) e lascia la bozza `Incomplete`.
- **Dipendenza:** WARP su bStation.

**Chiusura OR12 (2026-12-07, `dev` `0fd1f25`, demo ridistribuita):**

- **Decisione del committente:** mantenere la rev. 9 (qwen3.8-flash, reasoning `Off`, 4096). La policy permissiva è accettata **solo** per la sperimentazione personale su questa demo di sviluppo; non deve diventare il default di un ambiente di produzione o multiutente.
- **Pagamento scartato** ([handoff](20261207-OR12-payment-total-token.md)):
  - **Causa:** sullo scontrino sintetico il trascrittore aveva perso l'importo della riga «TOTALE COMPLESSIVO». L'interprete ha quindi indicato come totale il token della riga «PAGAMENTO ELETTRONICO»; il totale lo consumava e il pagamento cadeva con `TokenAlreadyUsed`. Il «totale stampato 24,49» mostrato prima era in realtà il pagamento, che confermava se stesso.
  - **Correzione:** il token di una riga di pagamento resta al pagamento. Il totale prende l'importo della propria riga etichettata, se c'è; altrimenti viene segnalato come mancante. Nessun importo è contato due volte; EVR3 invariato.
  - **Stato della bozza:** se il totale è letto, la bozza risulta `Completed` senza anomalie (replay offline). Sullo scontrino sintetico resta `Incomplete` per il totale non trascritto, motivo legittimo. Sullo scontrino reale controllato dall’utente totale e pagamento erano già corretti.
  - **Test:** 5 nuovi test; suite 1228/1228 sul branch; mirati su dev 104/104.
- **Etichetta Sparky:** l'anteprima di rielaborazione ora dice «impostazione del deploy (Sparky)», verificato nella demo.
- **Nota deploy:** il redeploy Git di Portainer ricostruisce le immagini `:local` dal compose di `dev`; la nota precedente «la demo non ricostruisce le immagini» è superata. Le immagini `:baseline-20261207` restano intatte.
- **Spesa:** nessuna nuova chiamata AI. Revisioni 1–9 ed evidenze conservate.

**Da fare (registrato in TASKBOARD):** UX della revisione catalogo come dashboard del revisore; riquadri stimati agganciati alle righe reali; importo del totale perso dal trascrittore nei blocchi titolo; normalizzazione delle proposte di negozio (P.IVA nella ragione sociale, indirizzo duplicato nel campo città). Sessione di sviluppo chiusa: la sperimentazione dei modelli prosegue manualmente dalla demo. Analisi successiva (senza codice): [piano GEO-UX](../execution/GEO-UX-PLAN.md), con le diagnosi GEO-A/B/C e il [mockup](../design/receipt-review-compact-mockup.html), in attesa di approvazione.

---

# Checkpoint precedente — demo bStation su Sparky reale (provider llama.cpp riattivato)

**Demo bStation (2026-12-07):** lo stack Portainer `bbasket_dev` è collegato a Git (`dev`, `compose.yaml` della root, immagini `:local`) e ha lo schema beta.3 (ultima migrazione `AttestationAudit`). Partiva senza `Ai__Mode`, quindi in modalità Fake: il provider llama.cpp/Sparky risultava «non applicabile nella modalità del deploy». Correzione `dfc2654` (merge `c72cd2c`, pushato): il compose locale carica un `ai.env` privato **opzionale** da `BBASKET_PRIVATE_DIR` (senza file resta Fake; verificato con `docker compose config` in entrambi i casi); nota in [deploy/local/README.md](../../deploy/local/README.md). Su bStation `ai.env` (600, fuori Git, senza chiave) seleziona Sparky con `AllowPrivateHttp`, `DisableThinking` e l'allowlist `Qwen3.5-35B-A3B-GGUF` (quattro specialisti) + `LFM2.5-VL-3B-GGUF` (`ReceiptTranscriber`); ID verificati su `/v1/models`. Sparky è raggiungibile da bStation solo tramite Cloudflare WARP (Zero Trust, registrazione headless con token): host e rete `edge` dello stack verificati, LAN e internet invariati. Redeploy Git via API Portainer (rimosse le variabili `Ai__*` di stack inefficaci); API ready 200. Dal pannello: chiave Sparky salvata (cifrata), test connessione OK, revisione AI 5 con i cinque specialisti su Sparky. **Non ancora verificato:** nessuno scontrino elaborato con Sparky dopo il cambio (zero chiamate nel ledger). **Rischi:** l'elaborazione della demo dipende da WARP su bStation e dalla registrazione legata all'account SSO; OpenRouter risulta abilitato dal pannello con policy dati **permissiva** (scelta dell'amministratore, nessuno specialista lo usa). Primo scontrino reale nella demo: 5 chiamate Sparky tutte `Succeeded/Validated` (transcriber LFM 2×, media 8,2 s; extractor Qwen 38,8 s; resolver 14,4 s; classifier 6,3 s); unico intervento manuale i prezzi illeggibili di una riga, comportamento atteso. **Baseline conservata (locale, fuori Git):** backup coerente con `Backup-Local.ps1` (dump, blob, key ring, manifest con hash verificati, `pg_restore --list` OK) più copia della cartella privata senza token né chiave Sparky; immagini etichettate `bbasket-{api,web}:baseline-20261207` (le stesse di `:local`, costruite il 2026-12-06 22:26: la demo non ricostruisce le immagini al redeploy, da Git arriva solo il compose). Restore non provato. Prossimo: altri scontrini reali; eventuali prove di modelli diversi dal pannello (baseline = revisione AI 5).

---

# Checkpoint precedente — sviluppo spostato su bStation (Linux); test a data fissa corretto

**bStation (2026-12-06):** clone pulito da `origin` in `~/repos/personal/bBasket` (Debian 13, .NET SDK 10.0.404, Node 26.13.0 via nvm, PowerShell 7.7.0, Docker). Il lavoro locale del PC Windows è stato verificato: il WIP EV07 non committato in `C:\source\repos\babbubba\bBasket` (`feature/ev07-review-ui`) è superato da `23094fd` su `dev`; i checkpoint `refs/checkpoints/recovery-20261201/*` sono stati importati su bStation via bundle (solo locali, da conservare fino a G6); `receipt-result.json` (trascrizione reale) resta su Windows, fuori Git. Regressione su bStation: build Release 0 avvisi; frontend `npm ci`/audit/lint/typecheck/api:check/build verdi; suite con DB 1172/1173 → il test `CatalogRelinkTests.Product_merge_redirects_lookups_to_the_terminal_product_and_keeps_the_merged_rows` era a scadenza (GTIN creato senza `validFrom` = oggi, lookup al 2026-12-05: falliva dal 2026-12-06, anche in CI). Corretto fissando `validFrom = 2026-01-01` (solo test); suite 1173/1173. Non eseguiti su bStation: smoke Compose HTTPS (`Invoke-ComposeSmoke.ps1`), gitleaks. Prossimo invariato: aggiornamento dell'ambiente personale a beta.3 (previa autorizzazione) e collaudo utente su scontrini reali.

---

# Checkpoint precedente — EV (ADR-36) chiuso su dev; prerelease v0.1.0-beta.3

**Chiusura EV e beta.3 (2026-12-05, sessione Opus, [handoff finale](20261205-EV-final-coordinator.md)):** su `dev` il lavoro di Sonnet (EV07, EV06c, audit attestazioni `AttestationAudit`, pannello ZDR verificato; CI verde su `7d8f2c3`) più EVR3 (`71f6bad`, merge `963d67f`), che chiude i due rischi residui di ADR-36: due righe descritte citate insieme → `Unverified` fuori dai prezzi condivisi; etichetta di totale adottata solo con conferma dei pagamenti, altrimenti revisione e nessuna quadratura falsa. Regressione consolidata su `963d67f`: suite con DB 1173/1173, migrazioni coerenti (4 additive, ultima `AttestationAudit`), replay offline delle risposte reali invariato. Smoke live Sparky LFM + Qwen PASS funzionale su 3 scontrini sintetici ([evidenza](../evidence/20261205-EV-lfm-sparky-smoke.md)); limite noto: più righe `Unverified` e avvisi sistematici nel percorso nativo (sovrapposizione tile, righe a peso). Nessuna chiamata OpenRouter in questa fase. **Release `v0.1.0-beta.3` (2026-12-05):** prerelease da `main` = `dev` `948cf78` (CI verde), workflow Release PASS (immagini e bundle), `bbasket-deploy-0.1.0-beta.3.zip` + SHA-256 allegati. Pulizia: rimossi container di test `bbasket-ev-test-pg`, stack `bbasket-devtest` (volumi, reti, immagini), diagnostica personale (`.local-dev\diag`, harness), worktree temporanei EV e branch `fix/*` uniti; ambiente personale, backup e profilo Sparky privato non toccati. Ambiente personale NON aggiornato. Prossimo: aggiornamento dell'ambiente personale (RUNBOOK «Da 0.1.0-beta.2 a 0.1.0-beta.3», previa autorizzazione) e collaudo utente su scontrini reali.

---

# Checkpoint precedente — X4 (issue #1) integrato su dev e accettato; release v0.1.0-beta.2

**X4 (DONE, 2026-12-04):** tutto su `dev` (fast-forward da `feature/x4-stores-prices`, che include il merge di OR10). Pacchetti B1–B6, F1–F5 con review finali [R7/R8 backend](../reviews/20261203-X4-final-backend-review.md), [R9 frontend](../reviews/20261203-X4-final-frontend-review.md), [verifica B3](../reviews/20261204-X4-B3-verification.md), [review F3 fase 2](../reviews/20261204-X4-F3-phase2-review.md). Handoff: [backend](20261203-X4-B3-fix.md), [frontend](20261203-X4-F3-fix.md), [accettazione X4.09](20261204-X4.09-acceptance.md) con [evidenza](../evidence/20261204-X4.09-acceptance.md): 10 scenari + upgrade da beta.1 PASS su stack isolato sintetico, browser 1366/375 chiaro/scuro; difetti D1–D7 corretti e riaccettati. Suite backend 729/729; frontend lint (con `routes:check` nginx↔routes) / typecheck / build verdi. Migrazioni nuove: `X4Retailers`, `X4PrintedMerchantKey`, `X4PrintedHandleStoreSearch` (non reversibili: rollback solo da backup, vedi RUNBOOK «Da 0.1.0-beta.1 a 0.1.0-beta.2»).

**Non verificato:** screen reader reale, telefono fisico/PWA install, righe promozionali reali, scontrini reali (accettazione solo sintetica).
**Release `v0.1.0-beta.2` (2026-12-04):** prerelease da `main` = `dev` `c8cd245` (CI verde), workflow Release PASS, immagini GHCR `bbasket-{api,web}:0.1.0-beta.2`, bundle + SHA-256 allegati. **Ambiente personale `bbasket-personal` aggiornato** a 0.1.0-beta.2 con `Update-BBasket.ps1` (bundle dal tag in `%LOCALAPPDATA%\bBasket\releases\0.1.0-beta.2`): exit 0, 23 migrazioni (ultima `X4PrintedHandleStoreSearch`), login/ready/`/prezzi`/`/prezzi/fonti` 200, controlli RUNBOOK a 0; backup pre-aggiornamento `backups-bbasket-personal\bbasket-personal-20261204-083817-v0.1.0-beta.1`. Prossimo: collaudo utente X4 su scontrini reali. Stack di prova `bbasket-x4acc` rimosso (volumi, immagini, cartella privata); issue #1 chiusa.

**Consolidamento beta.3 (2026-12-05, chiuso: vedi checkpoint sopra):** EV06c (matrice finale), EV07 (UI di revisione con attestazione dell'importo) e l'audit persistente delle conferme manuali (tabella `receipt_amount_attestation_audit`, migrazione `AttestationAudit`) sono integrati nel branch di consolidamento (suite 1148/1148, frontend verde); pannello OpenRouter/ZDR verificato in Chrome reale su stack isolato ([evidenza](../evidence/20261205-B3-panel-ev07-audit.md), [handoff coordinatore](20261205-B3-coordinator.md)). Le correzioni della sessione Opus sulle perdite residue di importo (`fix/receipt-evidence-amounts` `76e1949`: etichetta di totale e pagamento dalla riga visiva, doppia conferma righe+pagamenti) sono acquisite nel branch; suite del codice unito 1166/1166. I test live OpenRouter/Sparky e la rivalutazione dei due articoli completi citati insieme di ADR-36 non sono stati eseguiti da questa sessione (rischio accettato invariato): restano alla sessione Opus, il cui esito va riportato prima del tag.

**Convergenza su dev (2026-12-04):** OR11 (issue #2 punto 3, ADR-35) integrato su `dev` dalla sua sessione, stato REVIEW. EV fase 1 (ADR-36, evidenza canonica e associazione importi) integrata da `fix/receipt-evidence-amounts` ([handoff](20261204-EV-INT.md)): migrazioni rigenerate dopo `OrDataPolicy`, suite 1086/1087, frontend verde; fase 2 (EV07 UI, EV06c) da fare. I branch EV sono su GitHub; da rimuovere con i worktree `bBasket-ev*` quando la fase 2 parte da `dev`. Questi cambi non sono nella beta.2: richiedono una nuova release.

---

# Checkpoint precedente — epic OR (OpenRouter): OR-G1 PASS, OpenRouter sperimentale

**Stato OR (2026-12-02):** OR-G1 PASS: upgrade drill su 6aa763e, regressione 629/629, smoke live Sparky post ADR-34 su 4b7440a PASS ([evidenza](../evidence/20261202-OR-sparky-regression-2.md), commit e07ab54). OR-G2, OR-G3, OR-G4 BLOCKED (OpenRouter live, serve chiave dedicata con limite di spesa e autorizzazione scritta); G6 PENDING. OpenRouter è funzionalità **sperimentale** fino alla chiusura di OR-G2/G3/G4 (avviso in [deploy/release/README.md](../../deploy/release/README.md)).

**Prossimi passi (autorizzati dal committente):** (1) release `v0.1.0-beta.1` prerelease privata sperimentale, gate aperti non bloccanti: G6 e OR-G2/G3/G4; (2) reinstallazione pulita dell'ambiente personale (autorizzata). OR08 live resta in attesa di chiave e autorizzazione di spesa.

**Epic OR — storico precedente:** ADR-34 e dashboard verificate, live bloccato.

**OR10 / issue #2 punti 1-2 (DONE candidate, 2026-12-02):** motivo del rifiuto OpenRouter nel log, codice `NoCompliantEndpoint` fino a ledger/job/UI, avviso ZDR non bloccante nel pannello ([handoff](20261202-OR10-issue2-error-reason.md)). Punto 3 (flag `data_collection`, ADR-35 + migrazione) pianificato per il 2026-12-03 04:30 Europe/Rome se X4 è su `dev`.

**OR11 / issue #2 punto 3 (REVIEW, 2026-12-04, integrato su `dev` dopo X4):** policy di conservazione dei dati di OpenRouter configurabile dal pannello Admin AI → Provider → OpenRouter ([ADR-35](../adr/DECISIONS.md#adr-35), [handoff](20261204-OR11-data-policy.md)). Protetta (default: `data_collection: "deny"`, `zdr: true`) o permissiva (`allow`/`false`, conferma esplicita); `allow_fallbacks: false` e `require_parameters: true` sempre; colonna `data_mode` con default sicuro, fence dei job e audit di ADR-34, policy applicata nel ledger (`data_policy`). Migrazione `OrDataPolicy` rigenerata sopra X4; **EV deve rigenerare la propria migrazione e riesportare OpenAPI/client** quando entra (procedura nell'handoff).

**Epic OR ([handoff coordinatore 2](20261202-OR-coordinator-2.md), [handoff coordinatore 1](20261202-OR-coordinator.md)):** OpenRouter è un provider opzionale per specialista, accanto a Sparky/Fake (ADR-33). Con ADR-34 provider URL e API key si configurano dal pannello admin (chiave cifrata con key ring, mai restituita in chiaro). Ledger `processing.ai_usage_calls`, budget locale, dashboard `/admin/ai/consumi` verificata in browser (totali riconciliati), OpenAPI usage tipizzato. Test backend 629/629 su 71faf9b, frontend api:check/typecheck/lint/build verdi, smoke offline `tests/smoke/live-openrouter` 10/10.

**Gate:** OR-G1 PENDING (smoke Sparky live da ripetere dopo ADR-34); OR-G2, OR-G3, OR-G4 BLOCKED. OR04 DONE, OR06 DONE, OR05 REVIEW (ricerca modelli non verificabile senza catalogo), OR08 BLOCKED, OR09 DONE. Ambiente personale NON aggiornato.

**Prossimi passi:** (1) ripetere smoke live Sparky sul dev attuale per OR-G1; (2) con chiave dedicata e autorizzazione scritta di spesa (modelli, MaxCalls, MaxSpendUsd): OR08 live sui 5 specialisti e pipeline mista; (3) aggiornamento ambiente personale previa autorizzazione (RUNBOOK-aggiornamento.md); (4) rimozione stack di test `bbasket-orui` con `docker compose -p bbasket-orui down --volumes`.

## Checkpoint precedente — X3 con correzioni dal collaudo, preview personale 0.1.0-preview.743eaf5

`dev` contiene X3 (merge `3535f01`) e le correzioni dal collaudo utente (merge `743eaf5`). G0a–G5 PASS; G6 PENDING.

**X3 follow-up (REVIEW, [handoff](20261202-X3-followup.md)):** pagina «Le mie proposte» leggibile (nome da `canonicalName`, marca/formato, filtri per stato, dettaglio a schede, link allo scontrino di origine via `evidenceReceiptId` e alla curatela); famiglie del form riga con `limit=100` (200 dava 422: famiglia mai proposta); campo Valuta con «Usa EUR» e motivi del blocco della conferma; riquadri: «x» isolato condivide lo slot della riga successiva e il raffinatore aggancia le righe regolari sopra le bande fuse (resto stimato). 471/471; smoke proposte e foto reale su Sparky PASS. Gli scontrini già estratti cambiano riquadri solo con «Rielabora immagini».

**X3 (REVIEW):** revisione scontrino e catalogazione ([handoff](20261201-X3-coordinator.md), [evidenza](../evidence/20261201-X3-review-catalog-live.md), [packet con cause](20261201-X3-packet.md)). Descrizione stampata senza coda economica (`line-text-v2`), identità `line-id-v1` indipendente da prezzo/IVA, `product-resolve-v4` con nome commerciale discriminante e variante, anomalie con stato calcolato (Open/ResolvedManual/ResolvedAuto/NeedsVerification) e `activeWarnings`, propagazione alle occorrenze equivalenti, stato e link della proposta sulla riga, `from-line` sulle occorrenze equivalenti, ricalcolo solo risoluzione (`POST .../resolution/recompute`, migrazione `X3ResolutionJobs`), pulsanti con testo bianco su `#c2410c` (5,18:1). 468/468; smoke live A–K PASS. Le proposte del collaudo personale erano salvate (Draft): mancava la loro visualizzazione sulla riga.

**X2 (REVIEW):** pipeline di acquisizione corretta e integrata ([handoff coordinatore](20261201-X2-coordinator.md), [evidenza live](../evidence/20261201-X2-integration-live.md)): trascrizione a sotto-tile + OTSL a celle (A2), interpretazione v5 con note/importi illeggibili/pagamenti/intestazione strutturata (B2), raffinatore box + resolver v3 a lotti da 10 (C2), budget 6 chiamate di risoluzione / tetto 30, fusione delle letture al taglio dei tile. Correzione pagamenti ([evidenza](../evidence/20261201-X2-payments-live.md)): metodo dall'etichetta stampata, dettaglio del footer accoppiato e non ricontato, difetto con pagamenti incompleti segnalato come quadratura non verificabile, nessun `UncitedRow` dopo il totale; 430/430, live R1/R2/R3/R5/R6 (R2 ora quadra). Residui: riga fantasma al taglio (R5), valuta non letta su DPiù (`MissingCurrency`), 2 `DroppedEvent` su R6.

**Fatto:** recupero Codex M4/M5 completo ([T28](20261201-T28-recovery.md), [T29](20261201-T29-recovery.md), [T31](20261201-T31-recovery.md), [T32 foto](20261201-T32-photo.md)); [G5 live](../evidence/20261201-G5-live-smoke.md) e [G4 live](../evidence/20261201-G4-live-smoke.md) con fix dallo smoke (`833b038`, `00fab86`, `fd19fff`); [T34 sicurezza/restore](20261201-T34-security.md) (334/334, rischi medium R1 ledger revoche, R2 purge manuale nel [runbook](../runbooks/operations.md)); [pacchetto release](20261201-release-packaging.md) (`.github/workflows/release.yml` su tag `v*` → GHCR `bbasket-api`/`bbasket-web` senza `latest`; `deploy/release/` compose a sole immagini, profilo VPS, script install/account/start/stop/status/logs/backup/update+rollback/restore, provati su stack usa e getta con AI fake).

**Aperto / prossimi passi**
1. T33 REVIEW ([evidenza](../evidence/20261201-T33-specialists.md)): difetto batch ProductResolver chiuso da X2 (v3, lotti da 10, validazione per elemento; token misurati nell'evidenza X2). Lo stack `bbasket-nutrition-live-4dad57ca` ha l'api ricreata con immagine `bbasket-t33-api:fix1` e dati sintetici T33.
2. Release `v0.1.0-beta.1`: dopo T33, tag su commit dev con CI verde, GitHub Release prerelease (note: funzioni, limiti, installazione da `deploy/release/README.md`), verificare workflow Release e rendere pubblici i pacchetti GHCR (nascono privati) o `docker login ghcr.io`.
3. Ambiente personale `bbasket-personal` **aggiornato** (non reinstallato) a `0.1.0-preview.743eaf5` con `Update-BBasket.ps1 -SkipPull` (immagini locali da worktree pulito su `743eaf5`): backup pre-aggiornamento verificato `%LOCALAPPDATA%\bBasket\backups-bbasket-personal\bbasket-personal-20261202-005231-v0.1.0-preview.048b4ad` (il precedente `...-20261201-230038-v0.1.0-preview.3f72c36` resta), nessuna nuova migrazione, login 200, ready 200; dati conservati (1 utente, 2 grant, 8 scontrini, 127 righe, 8 importi manuali, 70 proposte in 47 bundle). X3 → DONE dopo il collaudo utente.
4. Misura CPU/RAM a riposo e durante uno scontrino; VPS non deployata. Quartz concorrenza fissa a 1 (non configurabile), arm64 rinviato.
5. T03/T35: nessun dispositivo Android (`adb devices -l` vuoto). G6 bloccato su prova fisica.

**Ambienti Docker attivi:** `bbasket-x2-live-3761a0e` (smoke pagamenti X2, porta 58464, account sintetici, fermo), `bbasket-nutrition-live-4dad57ca` (smoke G4/G5/T33, porta 58463, account sintetici; spegnibile con `docker compose -p <nome> down`, volumi conservati), `bbasket-t18-live-27ff5f2c`, container DB di test `bbasket-*-verify-pg`, `bbasket-m3-pg`. `bbasket-local` fermo e preservato. Volumi `bbasket-nutrition-live-*` vecchi eliminabili solo con autorizzazione.

**Privati, fuori Git:** foto e kit `%LOCALAPPDATA%\bBasket\private\nutrition-20261201`, G4 `...\private\g4-20261201`, T34 `...\private\t34-20261201`. `receipt-result.json` non tracciato nel worktree `dev` contiene una trascrizione reale: mai committarlo. Checkpoint Codex `refs/checkpoints/recovery-20261201/*` solo locali, conservati fino a G6.

## Evidenza M3

M3 completato su `dev`: catalogo e tassonomia (T20), alias e retrieval (T21), resolver (T22), classificatore (T23), proposte, curatela, relink, merge e idempotenza (T24), orchestrazione specialisti (T25), UI catalogo, curatela, proposte e admin AI (T26), più il follow-up T18 X1 (anomalie consultabili, budget per segmento). G3 PASS con test A→B automatico e smoke live su Sparky (R1, R3, admin, UI 375 px chiaro/scuro). [Handoff coordinatore](20261201-M3-coordinator.md) · [Evidenza live](../evidence/20261201-G3-live-smoke.md) · [A→B](../evidence/20261201-G3-acceptance.md)

## Storico

T18 DONE e G2 PASS sul ramo `codex/t18-live`: trascrizione LFM con layout nativo, interpretazione Qwen per riferimenti, ricostruzione e validazione deterministiche in .NET. [Evidenza](../evidence/20261201-T18-live-two-stage.md) · [Handoff](20261201-T18-live-coordinator.md)
