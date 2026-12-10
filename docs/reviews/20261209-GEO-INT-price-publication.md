# Pubblicazione dei prezzi condivisi con R1/R2/R3 aperti — analisi e interruttore fail-closed

- Data: 2026-12-09. Analista indipendente (subagente, Opus 5.5), **sola lettura** del codice prodotto e del database della demo.
- Albero: `integration/geo-safe` a 700a1e6, stesso contenuto prodotto di origin/dev cc17bd2.
- Base: [review di integrità degli importi del 2026-12-08](20261208-GEO-consolidated-amount-integrity.md) (R1, R2, R3).
- Nessuna chiamata AI, nessuna foto reale, nessun dato personale.
- Sonda sintetica in un worktree staccato, ora rimosso. Sorgente e output in `20261209-GEO-INT-publication-probe/`.
- Postgres usa e getta `bbasket-pubrev-pg`, rimosso a fine lavoro.

## Sintesi

1. **Oggi un importo sbagliato può arrivare ai prezzi condivisi**, ma solo dopo diversi gesti umani. Nessuno di questi gesti è un controllo dell'importo della riga `Verified` sbagliata:
   - l'opt-in prezzi del workspace attivo;
   - la conferma "Normale" dello scontrino, che richiede il ledger `Reconciled`;
   - quantità e unità di vendita digitate a mano dal proprietario sulla riga. L'estrazione non le valorizza mai.
   - Nessun job, recovery o backfill conferma uno scontrino da solo.
   - Il caso realistico è **R1 "pareggiato"**: il proprietario riempie la riga vicina senza importo con la differenza rispetto al totale, per far quadrare lo scontrino. Il ledger va `Reconciled` e **due** prezzi sbagliati diventano pubblicabili. La sonda lo prova.
   - R2 e R3 sono fermati dal totale dichiarato, salvo coincidenze aritmetiche o un totale modificato a mano.
2. **L'unico interruttore esistente senza modifiche al codice** è la revoca dell'opt-in "Prezzi osservati", per workspace, dalla pagina Impostazioni.
   - È fail-closed e reversibile.
   - Lascia intatti ledger, storico personale, conferma e attestazione.
   - Ritira subito le osservazioni del workspace.
   - Limite: mentre è spento il mercato non riceve nulla, nemmeno gli importi verificati a mano. Il collaudo resta possibile solo sul lato privato.
   - Per collaudare anche il mercato con verifica manuale serve la modifica minima della §3.2: interruttore server, spento per default, nessuna migrazione.
3. **Demo** (solo conteggi):
   - opt-in prezzi **attivo** (1 workspace);
   - **0 osservazioni** condivise;
   - 9 fonti, tutte `PendingIdentity` e nate dall'unica conferma manuale;
   - 7 delle 9 righe sono `Verified`, quindi diventerebbero pubbliche senza attestazione appena il proprietario completasse identità, quantità e unità.
4. **Separazione dei tre concetti**: oggi `LineAmountAssociation` mescola la geometria con la parola del proprietario e decide da solo la pubblicabilità. L'integrità economica esiste solo per scontrino.
   - Proposta: tre assi per riga (geometria, integrità economica, parola del proprietario) e pubblicabilità derivata dalla policy.
   - È un **cambio sostanziale**: serve un ADR approvato.
   - L'interruttore temporaneo della §3.2 è invece un **irrigidimento compatibile** con ADR-36, da registrare come addendum. Sospende temporaneamente il "nessun click per prezzo" della spec 01.

## 1. Percorso completo e gate

### 1.1 Catena

| Passo | Dove | Cosa decide |
|---|---|---|
| Estrazione → associazione per riga | `ReceiptReferenceAssembler.cs:420-431` (declassa `Verified`→`Unverified` per conflitti noti); `ReceiptExtractionMapper.cs:125-131` (`AssociationOf`: segmento con regola spaziale e valore assente = `Unverified`, fail-closed; senza regola = `NotAssessed`) | `Verified` / `Unverified` / `Conflict` / `NotAssessed` |
| Dedup della sovrapposizione fra segmenti | `ReceiptExtractionMapper.cs:190-194` (frammento uguale solo con `PositionOverlap >= 0.8`), `:237-243` (riga già nota → `Stricter`) | Origine di R2: sotto 0,8 la stessa riga stampata diventa una seconda riga |
| Quantità / unità | `ReceiptReferenceAssembler.cs:266-273`: la riga ha quantità `Printed` solo se q×u = importo, e **`SaleUnit` è sempre `null`** (6° argomento); `ReceiptExtractionMapper.cs:246-254` | Senza intervento del proprietario la riga non ha unità di vendita |
| Anomalie → copertura | `ReceiptExtractionMapper.cs:66` (qualsiasi anomalia → copertura incompleta) | Serve la spunta di copertura |
| Fine job | `ProcessingJobStore.cs:398-405`: la bozza va sempre in `NeedsReview`, **mai conferma automatica**; `ReceiptResolutionApplier.cs:40-66` collega in automatico negozio e prodotto da evidenza verificata (`VerifiedAlias`) | Identità precompilata, nessuna pubblicazione |
| Modifica della bozza | `ReceiptDraftLines.cs:138-146`: quantità/unità digitate → `QuantitySource=Manual`; l'associazione diventa `Manual` **solo se l'importo cambia** (`PricePublicationPolicy.cs:25-32`); `ReceiptWorkflow.cs:133` incrementa la versione della bozza | Una riga `Verified` resta `Verified` anche dopo il salvataggio |
| Attestazione per riga | `ReceiptAmountAttestation.cs:36-42`, `PricePublicationPolicy.cs:44-50`: solo `Unverified`/`Conflict`, `Verified` → 409 `amount_attestation_not_required`; UI: `receipt-detail.ts:158,631-632` mostra "Importo da verificare" solo per quei due stati | La riga `Verified` sbagliata non viene mai segnalata |
| Ledger | `ReceiptLedger.cs:43-53` (`TotalMismatch` = Review), `:66-67` (`MissingTotal` = Required), `:72-73` (`IncompleteCoverage` = Review); `LedgerContracts.cs:89-93` | Conferma normale solo con `Reconciled` |
| Copertura | `ReceiptPublicationWorkflow.cs:228,246-256`: completa solo se l'estrazione era completa **e** la versione della bozza non è cambiata, oppure se c'è la spunta (`receipt-detail.ts:447-452,1245`) | Una bozza AI modificata richiede sempre la spunta "Ho verificato tutte le pagine e le voci" |
| Conferma | `ReceiptPublicationWorkflow.cs:30-109`: `Normal` → revisione `Reconciled`, `Discrepancy` → revisione `Discrepancy` (`:73`), poi `prices.RevisionPublishedAsync` (`:95`) **nella stessa transazione** | Gesto umano unico per scontrino |
| Fonte → osservazione | `PriceProjection.cs:43-62` (una fonte per riga prodotto), `:241-267` (fatti), `:287-308` (insert/attivazione/disattivazione) | |
| Policy | `PricePublicationPolicy.cs:115-165`, nell'ordine: scontrino attivo e revisione corrente; **`Reconciled`** (`:119`); identità verificata di prodotto, negozio+catena e formato (`:122-126`); **`AmountTrusted`** (`:128`, `:171-172`: `Verified`, `Manual`, `Attested`, `NotAssessed`); valuta; **quantità nota** (`:131`); **unità di vendita** (`:132`); importo; attribuzione sconti; normalizzazione; **opt-in** (`:163`) | |
| Mercato condiviso | `MarketQuery.cs:56`: solo `is_active` e prodotto `Verified` | Nessun filtro di configurazione |

### 1.2 Dove un prezzo diventa condiviso senza un gesto umano sull'importo

Ogni fonte nasce da una revisione pubblicata. Solo due percorsi creano revisioni:
- la conferma del proprietario;
- il relink esplicito del proprietario (`NonEconomicRevision.cs:17-41`, `CatalogRelink.cs:11-15`), che copia l'associazione della riga (`ReceiptSnapshot.cs:130`).

Nessun job, recovery Quartz o fine-elaborazione conferma (provato: `ProcessingJobStore.cs:398-405`; il pulsante di conferma è l'unico chiamante nella UI, `receipt-detail.ts:900`).

Una fonte già creata può però passare a `Published` **dopo**, senza che nessuno guardi di nuovo l'importo:
1. **concessione dell'opt-in**: backfill di tutto lo storico `Active` e nuova valutazione (`ContributionService.cs:102,120` → `PriceProjection.cs:88-92,136-152`);
2. **gesto del curatore su un'identità** (approvazione, riattivazione, merge di prodotto, formato, negozio o catena): `ProposalReview.cs:448,480`, `CatalogRevocation.cs:83`, `CatalogMerge.cs:55` → `PriceProjection.cs:99-127`;
3. **operazione `--migrate` / `--backfill-prices`** a ogni deploy (`Program.cs:71`, `docs/runbooks/operations.md:25`): rivaluta i workspace con opt-in attivo;
4. **"Rivaluta" del proprietario** dalla diagnostica (`MarketEndpoints.cs:58`).

In tutti e quattro i casi la fiducia nell'importo è quella fissata alla conferma, cioè l'associazione della riga. Una riga `Verified` non richiede mai la parola del proprietario.

### 1.3 Gate esistenti, in sintesi

| Gate | Ferma un `Verified` falso? |
|---|---|
| Opt-in prezzi del workspace (default spento, `ContributionService.cs:58-60`) | Sì, ma tutto o niente per workspace |
| Conferma `Normal` solo con `Reconciled`; `Discrepancy` → `Ineligible` (provato da `ReceiptPublicationTests.Discrepancy_requires_the_live_grant_and_reason_and_is_excluded_from_price_sources`, eseguito, exit 0) | Sì se la somma non torna; **no** se torna |
| Copertura (anomalie → spunta obbligatoria) | No: la spunta riguarda pagine e voci, non gli importi delle righe `Verified` |
| Anomalie `UnreadAmount`/`UncoveredAmount`/`AmountAssociationConflict` | Si risolvono solo sulla riga collegata (`ReceiptAnomalyReview.cs:35-45`); **le altre righe del segmento restano fidate** |
| `AmountTrusted` (ADR-36 D4) | Solo per `Unverified`/`Conflict` (provato da `PriceGatingTests.A_conflict_line_stays_pending_review_without_an_observation_and_a_verified_line_is_published`, eseguito, exit 0: `Verified` + conferma → `Published`) |
| Identità verificata | No, è ortogonale (la risoluzione automatica la precompila) |
| Quantità nota e unità di vendita | **Di fatto sì per le righe estratte**: senza quantità e unità digitate dal proprietario la fonte resta `PendingReview` (`QuantityUncertain`/`SaleUnitUnknown`). È un effetto collaterale, non un controllo dell'importo: il proprietario digita "1 pz" senza confrontare l'importo |
| Curatore | No: approva identità globali, non vede gli importi privati |

## 2. R1, R2, R3: quando l'importo sbagliato arriva davvero al mercato

Condizioni comuni, tutte necessarie (provato nel codice, §1):
- opt-in attivo;
- riga prodotto con prodotto e negozio verificati, collegati in automatico o a mano;
- **quantità e unità di vendita digitate dal proprietario**;
- spunta di copertura;
- conferma `Normal` con ledger `Reconciled`.

La sonda `PublicationProbeTests` (ledger e policy di dominio reali, importi sintetici) è stata eseguita con exit 0, 4/4. Output in `20261209-GEO-INT-publication-probe/out-publication-probe.txt`.

### R1 — foto inclinata non normalizzabile, A01 `Verified` con l'importo della riga vicina

**Provato dalla review del 12-08** (`out-candidate-geo.txt:71`): A01 `Verified` 1,32 (stampato 0,95), A02 senza importo (`UnreadAmount`), 0,95 orfano (`UncoveredAmount`), ledger `NeedsReview` (dovuto 34,47 contro 35,42), copertura incompleta.

**Provato dalla sonda**, i due esiti possibili quando il proprietario completa A02:

| Cosa fa il proprietario su A02 | Esito |
|---|---|
| Digita l'importo stampato su A02 (1,32) | `TotalMismatch`, conferma normale bloccata. In `Discrepancy` la revisione è `Ineligible`. **Fermato.** |
| Digita la differenza col totale (0,95), cioè "fa quadrare" | `Reconciled`. A01 (`Verified` 1,32) e A02 (`Manual` 0,95) sono **entrambi `Published`/`Eligible`**, entrambi sbagliati |

Deduzione:
- il secondo comportamento è plausibile, perché la UI mostra la differenza col totale e segnala solo A02;
- A01 non riceve alcun badge, perché `Verified`;
- il secondo prezzo sbagliato (A02) è `Manual`, quindi nessuna separazione di stato lo distinguerebbe senza un segnale di integrità (§5).

**Cosa lo ferma oggi:** il totale, solo se il proprietario inserisce il valore stampato; la mancanza di quantità e unità.

**Cosa non lo ferma:** `AmountTrusted`, la copertura, il curatore, l'opt-in già concesso.

### R2 — stessa riga letta nella sovrapposizione, due righe `Verified`

**Provato dalla review del 12-08:** il dovuto aumenta della riga duplicata (349,03 contro 326,20).

**Provato dalla sonda:**
- con il totale stampato: `TotalMismatch`, conferma normale bloccata;
- in `Discrepancy`: `Ineligible`.

Con un totale assente: `MissingTotal` è Required (`ReceiptLedger.cs:66-67`), nessuna conferma possibile in nessuna modalità. La frase della review 12-08 "senza totale passa" vale per la copertura, non per la pubblicazione.

Passa solo se il totale dichiarato è uguale alla somma raddoppiata:
- totale letto male, oppure modificato dal proprietario per far quadrare;
- oppure, per coincidenza, la stessa estrazione perde un'altra riga di pari importo (deduzione).

In quel caso la sonda conferma che il ledger va `Reconciled`. Danno: due osservazioni con lo stesso prezzo **corretto** (conteggio gonfiato), non un prezzo sbagliato. Il ledger personale invece è sbagliato.

### R3 — colonna descrizioni promossa a `Refined` sulla riga sbagliata

**Provato dalla review del 12-08**, solo a livello di regola spaziale (E7c, 8/8 `Verified` falsi): la riga DESC k prende l'importo k+1, il primo importo resta orfano (`UncoveredAmount`) e il totale non torna. L'esito economico completo di E7c non è stato misurato.

**Provato dalla sonda:**
- spostamento di una riga con importo orfano diverso da quello preso in prestito dalla riga fuori tabella: `TotalMismatch`, bloccato;
- se i due importi coincidono: `Reconciled`, e le righe `Verified` spostate sono `Published` con prezzi sbagliati.

Deduzione: lo stesso "pareggio" di R1 vale per R3. Correggere solo la riga orfana alla differenza lascia `Verified` tutte le altre righe spostate, con il ledger quadrato.

### Ruolo di quantità e unità (provato)

Per **ogni** riga estratta l'unità di vendita è `null` (`ReceiptReferenceAssembler.cs:269-270`). La sonda conferma l'esito: senza quantità la riga è `PendingReview/QuantityUncertain`, senza unità `PendingReview/SaleUnitUnknown`, senza opt-in `PendingAuthorization`.

Oggi è quindi la barriera più efficace contro la pubblicazione di importi estratti. È però accidentale: chiede un dato diverso dall'importo e sparisce appena l'estrazione popolerà l'unità di vendita. Va considerata **non affidabile** come mitigazione.

## 3. Impedire la pubblicazione automatica

### 3.1 Oggi, senza codice: revoca dell'opt-in "Prezzi osservati"

**Dove si cambia**:
- UI: Impostazioni → "Prezzi osservati" → disattiva (`settings.ts:15-17,91-99`);
- API: `PUT /api/v1/contributions/Price` con `{"authorized": false}`, Idempotency-Key e CSRF (`ProposalEndpoints.cs:25-35`).

**Chi può farlo:** un utente autenticato del workspace (policy `BasketWorkspace`). La decisione è per workspace; nella demo c'è un solo workspace con scontrini. Non esiste un interruttore server o admin equivalente.

**Effetto** (`ContributionService.cs:77-123` → `PriceProjection.cs:88-92`), nella stessa transazione:
- ogni fonte viva diventa `PendingAuthorization`;
- ogni osservazione attiva del workspace diventa `is_active=false`, quindi sparisce dal mercato (`MarketQuery.cs:56`).

Provato da `MarketPriceTests.Opt_in_off_shares_nothing_on_publishes_automatically_revoke_withdraws_and_reauthorization_reuses_the_same_observation`, eseguito, exit 0.

**Cosa resta intatto:**
- ledger, revisioni e storico personale (`PersonalPriceEndpoints` legge le righe, non le osservazioni);
- revisione manuale, attestazione, conferma `Normal`/`Discrepancy`, diagnostica delle fonti;
- le fonti continuano a essere create e valutate.

**Prezzi già pubblicati:** ritirati, non cancellati. Nella demo sono 0.

**Limiti:**
- spegne tutto, anche gli importi `Manual` e `Attested`, quindi non permette di collaudare il mercato con verifica manuale;
- **la riattivazione ripubblica in blocco** tutto lo storico idoneo, comprese le righe `Verified` confermate nel frattempo (`PriceProjection.cs:136-152`, "anche per gli acquisti già registrati", `settings.ts:16`). Prima di riattivare, dopo la chiusura di R1–R3, rivedere le fonti `PendingAuthorization` dalla diagnostica (`GET /api/v1/contributions/price-sources`).

Alternativa procedurale, più debole: lasciare l'opt-in attivo e non compilare quantità e unità sulle righe `Verified` non controllate a mano. Si appoggia sulla barriera accidentale della §2 e non è raccomandata.

### 3.2 Modifica minima fail-closed (non implementata)

**Obiettivo.** Opzione server `PricePublication:TrustExtractedAmounts`, default `false`.
- Con `false` pubblicano solo gli importi con la parola del proprietario (`Manual`, `Attested`). `Verified` e `NotAssessed` vanno in `PendingReview` con un motivo nuovo, `AutomaticPublicationSuspended`.
- L'attestazione per riga è ammessa anche su `Verified` e su `NotAssessed` con importo.
- Con `true` torna esattamente il comportamento di `eligibility-v2`.
- Non è modificabile dal pannello: solo configurazione di deploy, coerente con "host consentiti solo dal deploy".

Il collaudo resta possibile: il proprietario confronta la riga con la foto, la attesta e conferma. Il prezzo arriva al mercato con audit persistente.

| File | Modifica |
|---|---|
| `src/backend/bBasket.Domain/Pricing/PricePublicationPolicy.cs` | `PriceSourceFacts.ExtractedAmountsTrusted` (bool, default `false`: un chiamante che lo dimentica è restrittivo); `AmountTrusted(association, extractedTrusted)`; in `Decide`, se l'associazione è `Verified`/`NotAssessed` e la fiducia è spenta → `PendingReview, AutomaticPublicationSuspended`. `Attest(current, shown, extractedTrusted)`: con fiducia spenta `Verified`/`NotAssessed` con importo → `Attested` |
| `src/backend/bBasket.Domain/Pricing/PriceSourceReasons.cs` | costante, voce in `All` (`:36`), consiglio `[ReviewReceipt]` (`:93`) |
| `src/backend/bBasket.Api/Market/PricePublicationOptions.cs` (nuovo) + `MarketEndpoints.cs:21` | `AddOptions<PricePublicationOptions>().Bind("PricePublication")` |
| `src/backend/bBasket.Api/Market/PriceProjection.cs:241-266` | inietta `IOptionsMonitor<PricePublicationOptions>` e valorizza il fatto |
| `src/backend/bBasket.Api/Receipts/ReceiptAmountAttestation.cs:36` | passa l'opzione ad `Attest` |
| `src/backend/bBasket.Api/Receipts/ReceiptContracts.cs` + vista riga (`ReceiptDraftLines.cs:251-254`) | campo additivo `AmountAttestationAvailable` (bool calcolato dal server), così la UI non conosce la configurazione. Rigenerare `src/frontend/openapi/api-v1.json` e l'SDK |
| `src/frontend/src/app/receipts/receipt-detail.ts:158,631-632` | `needsAmountCheck` usa il nuovo flag invece di `amountCheckStates` |
| `src/frontend/src/app/prices/price-text.ts:86-88` | etichetta del nuovo motivo |
| `docs/adr/DECISIONS.md` (addendum ADR-36), `docs/runbooks/operations.md` | decisione temporanea e passo operativo: dopo il cambio dell'opzione eseguire `--backfill-prices` (o `--migrate`) per applicarla alle fonti esistenti |

- **Migrazioni: nessuna.** Il motivo è testo libero; il vincolo `ck_price_sources_pending` riguarda solo lo stato (`ContributionModel.cs:37-38`).
- `RuleVersion` resta invariata: la modalità è visibile dal motivo. Volendo, si può portare a `eligibility-v3` dichiarandolo nell'addendum.

**Effetto sui prezzi già pubblicati:** al deploy con `--migrate`/`--backfill-prices` le osservazioni nate da righe `Verified`/`NotAssessed` vengono disattivate (fonte `PendingReview`), quelle `Manual`/`Attested` restano. Riaccendere l'opzione e rifare il backfill le riattiva con lo stesso id (`PriceProjection.cs:295-302`).

**Test** (orientati al rischio):
1. `PricePublicationPolicyTests`:
   - con fiducia spenta, `Verified` e `NotAssessed` → `PendingReview/AutomaticPublicationSuspended`; `Manual` e `Attested` → `Published`;
   - con fiducia accesa, gli esiti di `eligibility-v2` restano identici (tabella esistente);
   - `Attest` su `Verified` → `Attested` solo con fiducia spenta.
2. `PriceGatingTests` (`PostgresFact`):
   - riga `Verified` confermata con l'opzione al default → nessuna osservazione;
   - attestazione → `Published` con riga di audit;
   - opzione spenta con backfill → osservazione disattivata; opzione riaccesa → la stessa osservazione torna attiva;
   - invariante SQL (`PriceGatingTests.cs:~600`): con fiducia spenta nessuna fonte `Published` su riga `Verified`/`NotAssessed`.
3. Regressione: i test esistenti che si aspettano `Verified` → `Published` (`PriceGatingTests`, `MarketPriceTests`) vanno eseguiti con l'opzione accesa nell'`ApiFactory`, così provano che il comportamento v2 non cambia.
4. Contratto: OpenAPI additiva; nessun campo rimosso.

**Variante con meno clic** (stesso effetto, più codice): una spunta per scontrino alla conferma, "Ho confrontato ogni importo con lo scontrino", che promuove a `Attested` le righe `Verified` della revisione, con audit per riga. Rispetta la "conferma esplicita unica per lo scontrino" della spec 01:41, ma tocca il contratto di conferma. Da preferire se il collaudo riguarda scontrini lunghi.

**Variante più drastica** (nessuna verifica manuale verso il mercato): `PricePublication:Suspended=true` → ogni fonte `PendingReview`. Equivale a un opt-in spento a livello server, senza toccare il consenso degli utenti.

## 4. Stato della demo (SELECT in transazione READ ONLY su `bbasket_dev-postgres-1`, solo conteggi)

| Voce | Valore |
|---|---|
| Opt-in `Price` corrente | `is_authorized = true`, 1 workspace, 1 sola versione (concesso una volta, mai revocato). Anche Catalog, Alias e Nutrition sono concessi |
| Workspace con scontrini | 1 |
| Osservazioni di prezzo (`pricing.price_observations`) | **0** (attive 0, inattive 0) |
| Fonti di prezzo | 9, tutte `PendingIdentity/VerifiedIdentityRequired` |
| Righe delle 9 fonti | 7 `Verified` + 2 `Manual`; tutte senza prodotto, negozio, quantità nota e unità di vendita; revisione `Reconciled` |
| Origine | Tutte dall'unica conferma manuale (audit: 1 `Confirmed`, 0 `Relinked`). Nessuna nata da backfill o relink. Osservazioni nate automaticamente: 0. Da conferma: 0 |
| Attestazioni di importo (audit) | 0 |
| Scontrini | 1 `Active` (con revisione), 1 `Unpublished`, 2 `Voided`; audit: 3 `Reprocessed`, 2 `Voided` |
| Bozza aperta (`NeedsReview`) | 27 righe: 22 `Verified`, 5 `Unverified` |

**Lettura.** Oggi la demo non espone prezzi condivisi. Il rischio è latente:
- con l'opt-in attivo, le 7 righe `Verified` già confermate pubblicherebbero senza attestazione appena il proprietario aggiungesse identità, quantità e unità (revise → modifica → conferma);
- lo stesso vale per le 22 righe `Verified` della bozza aperta, se confermate allo stesso modo.

Una revoca oggi non ritira nulla, perché le osservazioni sono 0, e non cambia nient'altro nella demo.

## 5. Confidenza geometrica, integrità economica, pubblicabilità

### 5.1 Oggi (cosa è mescolato)

- **`LineAmountAssociation`** (`PricePublicationPolicy.cs:13`) è un solo campo con tre significati:
  - esito geometrico: `Verified`, `Unverified`, `Conflict`;
  - provenienza e parola del proprietario: `Manual`, `Attested`;
  - marcatore di storico: `NotAssessed`.

  Ogni azione del proprietario **sovrascrive** l'esito geometrico, che va perso: una riga `Manual` non dice più se la geometria era `Verified` o `Conflict`.
- **La pubblicabilità per riga è una funzione diretta di quel campo** (`AmountTrusted`, `:171-172`). "Geometria coerente" vale quindi come "importo vero".

  R1 e R3 mostrano che non è così: il `Refined` sulla riga sbagliata o l'interprete che cita la riga vicina restano geometricamente coerenti.
- **L'integrità economica esiste solo per scontrino** (`ReconciliationStatus` della revisione, ledger).

  Una riga non sa di trovarsi in un segmento con importi orfani, righe senza importo o duplicati della sovrapposizione. Un pareggio manuale riporta tutto a `Reconciled` e cancella il segnale (R1 pareggiato, R3).
- **La spunta di copertura** è un'attestazione per scontrino, ma non ha alcun effetto sulla fiducia degli importi.

### 5.2 Proposta: tre assi per riga, pubblicabilità derivata

| Asse | Valori | Chi lo scrive | Quando cambia |
|---|---|---|---|
| **Geometria dell'importo** (`amount_geometry`) | `NotAssessed`, `Unverified`, `Conflict`, `Consistent` (oggi `Verified`), con versione della regola | Solo l'estrazione | Mai dopo l'estrazione; una nuova elaborazione crea una nuova bozza |
| **Integrità economica della riga** (`amount_integrity`) | `Unknown`, `Sound`, `Suspect`, `Discrepancy` | Calcolo deterministico a ogni valutazione della bozza, congelato nella revisione alla conferma | Ricalcolata, mai editata |
| **Parola del proprietario** (`amount_owner`) | `None`, `Entered`, `Attested` | Solo il proprietario | `None`→`Entered` (importo cambiato davvero), `None`→`Attested` (attestazione), `Attested`→`Entered` (cambio successivo); mai indietro, salvo nuova estrazione |

Regole di `amount_integrity`, tutte deterministiche e senza euristiche sul testo:
- `Discrepancy`: revisione confermata in eccezione.
- `Suspect`, se vale almeno una condizione:
  - (a) nel segmento della riga l'estrazione ha prodotto `UnreadAmount`, `UncoveredAmount`, `AmountAssociationConflict` o `TileMergeConflict`, anche se poi risolte su un'altra riga. Copre R1 e R3: la riga A01 sta nel segmento dell'orfano;
  - (b) la riga ha un gemello con stesso testo e importo nella banda di sovrapposizione di un segmento adiacente. Copre R2 anche con il totale manomesso;
  - (c) il ledger della bozza era `TotalMismatch` sull'ultima estrazione ed è tornato `Reconciled` solo per modifiche del proprietario ad altre righe. Copre il pareggio.
- `Sound`: ledger `Reconciled` e nessuna delle condizioni sopra.
- `Unknown`: storico.

**Pubblicabilità** (calcolata dalla policy, mai salvata come input; motivo esposto):
- **Modalità automatica**, ammessa solo dopo la chiusura di R1–R3 con i criteri della review 12-08: pubblica se `integrity = Sound` e (`geometry = Consistent` oppure `owner ∈ {Entered, Attested}`).
- **Modalità manuale**, quella temporanea della §3.2: pubblica se `integrity ∈ {Sound, Suspect}` e `owner ∈ {Entered, Attested}`. Un `Suspect` richiede l'attestazione anche se `Entered` prima del sospetto.
- **Mai**: `Discrepancy`; `Suspect` senza la parola del proprietario data dopo che il sospetto gli è stato mostrato.
- Restano invariati i gate di identità, quantità, unità, sconti, opt-in, scontrino attivo e revisione corrente.

### 5.3 Impatto

**Schema:**
- tre colonne additive su `personal.receipt_line_versions`, una migrazione;
- `amount_association` resta derivata per compatibilità;
- backfill: `Verified`→(`Consistent`, `None`), `Unverified`→(`Unverified`, `None`), `Conflict`→(`Conflict`, `None`), `Manual`→(`NotAssessed`, `Entered`, geometria persa), `Attested`→(`Unverified`, `Attested`, il valore più prudente tra quelli possibili), `NotAssessed`→(`NotAssessed`, `None`);
- `amount_integrity` = `Unknown` sullo storico.

**Policy e audit:**
- nuova `eligibility-v3`, con fonti separate per versione già gestite da `PriceProjection.BackfillAsync` (`:136-152`, nessuna fonte parallela);
- l'audit di attestazione resta.

**API:** campi additivi `amountGeometry`, `amountIntegrity`, `amountOwner`, `pricePublishable` + `priceReason` in `ReceiptLineView`. `amountAssociation` è deprecato ma presente.

**UI:**
- tre informazioni distinte nella riga;
- "Importo da verificare" guidato dalla pubblicabilità e non dalla sola geometria;
- la spunta di copertura resta distinta.

**Test:**
- matrice pura della policy v3;
- regole di `Suspect` sui casi della review 12-08 (R1 `T-H2-NEIGH-a-3`, R2 `TL-H0-jit3`, R3 E7c) come test discriminanti;
- invariante SQL: nessuna fonte `Published` con `integrity ∈ {Suspect, Discrepancy}` senza la parola del proprietario.

### 5.4 ADR o irrigidimento?

- **Interruttore della §3.2: irrigidimento compatibile.**
  - È fail-closed, reversibile e senza schema; resta dentro D2 e D4 di ADR-36 (pubblica un sottoinsieme di ciò che oggi pubblica).
  - Va però registrato come **addendum di ADR-36 con approvazione del committente**, perché sospende temporaneamente il "nessun click per prezzo" della spec 01:41.
  - La richiesta del committente ("impedire la pubblicazione automatica… mantenere il collaudo con verifica manuale") è la decisione di merito; il coordinatore deve solo registrarla e confermarla esplicitamente.
- **Tre assi: cambio sostanziale.**
  - Cambia il modello di ADR-36 D2 (semantica dell'associazione) e la policy D4.
  - Introduce un nuovo stato economico per riga e una migrazione.
  - Cambia contratto e UI.
  - Serve un **nuovo ADR approvato** (o una revisione formale di ADR-36) prima dell'implementazione.

## Comandi (exit code)

| Comando | Ambiente | Exit | Esito |
|---|---|---|---|
| `psql` in transazione READ ONLY (2 script, solo `count`/`GROUP BY`) via `docker exec bbasket_dev-postgres-1`, credenziali dell'ambiente del container, non stampate | demo | 0 / 0 | §4 |
| `dotnet test … --filter FullyQualifiedName~PublicationProbe` (sonda in worktree staccato a 700a1e6) | .NET 10, nessun DB | 0 | 4/4, `20261209-GEO-INT-publication-probe/out-publication-probe.txt` |
| `dotnet test … --no-build --filter FullyQualifiedName~MarketPriceTests.Opt_in_off_shares_nothing` | Postgres usa e getta `bbasket-pubrev-pg` (postgres:18.7, porta casuale su 127.0.0.1) | 0 | 1/1 |
| `… --filter FullyQualifiedName~Discrepancy_requires_the_live_grant` | idem | 0 | 1/1 |
| `… --filter FullyQualifiedName~A_conflict_line_stays_pending_review` | idem | 0 | 1/1 |
| Primo tentativo con filtro combinato a tre clausole / filtro `Name~` | idem | 0 / 0 | 2 test trovati / nessun test trovato: errore di filtro, ripetuto per singolo test sopra |

Container usa e getta fermato (`--rm`); worktree `analysis-publication` rimosso.

## Limiti

- La sonda usa ledger e policy reali, ma con righe e componenti costruiti a mano. Lo stato "R1 come estratto" vi risulta `Invalid` (componente contato senza importo) invece del `NeedsReview` della pipeline reale (`out-candidate-geo.txt:71`). Non cambia gli esiti dopo l'intervento del proprietario, che sono quelli che contano.
- Non è stato eseguito end-to-end (upload → job → bozza → modifica → conferma → osservazione) il pareggio di R1 con il trascrittore finto: la catena è provata pezzo per pezzo (review 12-08 per l'estrazione, sonda per ledger e policy, `PriceGatingTests` per conferma e osservazione).
- Le frequenze reali di R1/R3 con un modello vero non sono note (vedi review 12-08).
- Nel worktree di integrazione è presente una directory non tracciata `docs/reviews/20261209-GEO-INT-wip-probes/` che non appartiene a questa analisi: non toccata.
