# Review indipendente — sospensione della pubblicazione automatica dei prezzi (GEO-INT, PR #4)

- Data: 2026-12-09
- Oggetto: PR #4, branch `feature/geo-int-publication-hold` a `659a0cc`, confrontato con `origin/dev` (`cc17bd2`)
- Ruolo: revisore indipendente per integrità dei prezzi e sicurezza. Ho solo letto il codice di prodotto: nessun commit, nessun push, nessun commento sulla PR.
- Riferimenti: [review 2026-12-08](20261208-GEO-consolidated-amount-integrity.md) (R1, R2, R3), [analisi 2026-12-09](20261209-GEO-INT-price-publication.md) §3.2, addendum ADR-36 in `docs/adr/DECISIONS.md`, handoff `docs/handoffs/20261209-GEO-INT-publication-hold.md`
- Dati: solo sintetici. Nessuna chiamata AI, nessuna foto reale.

## Verdetto

**REQUEST CHANGES.** La correzione richiesta è piccola e circoscritta.

Il gate sul server è costruito bene: esiste un unico scrittore delle fonti `Published` e delle osservazioni attive, l'opzione è letta una sola volta per valutazione, il default è sicuro su compose e release, e con `true` il comportamento è quello di prima. Resta però un percorso **provato**, raggiungibile dalla UI ordinaria, che con l'opzione al default rende pubblico un importo estratto che il proprietario non ha né inserito né confermato (F1). È proprio il caso che il committente ha chiesto di impedire, e l'addendum («un importo cambiato rende la riga `Manual`») e il runbook §13 lo danno per escluso. Il meccanismo esisteva già prima della PR, ma la PR lo estende alle righe `Verified` e `NotAssessed`, che dovrebbe trattenere. Con la correzione di F1 il mio verdetto diventa APPROVE WITH RESIDUALS (F2–F6).

## Rilievi

### F1 — ALTA — Svuotare un importo digitato pubblica come `Manual` l'importo estratto (provato; meccanismo preesistente, esposizione estesa dalla PR)

- `src/backend/bBasket.Api/Receipts/ReceiptDraftLines.cs:127`, `:142`, `:145`
- `src/backend/bBasket.Domain/Pricing/PricePublicationPolicy.cs:25-29` (`AfterOwnerSave`)

**Scenario (UI ordinaria, opzione al default `false`):**
1. L'estrazione legge una riga prodotto `Verified` con `PrintedAmount` 1,32. La riga è trattenuta (`AutomaticPublicationSuspended`).
2. Il proprietario digita 0,95 e salva. La riga diventa `Manual` con `ManualLineAmount` 0,95.
3. Il proprietario svuota il campo importo (per annullare la correzione o per «ripristinare») e salva. `AfterOwnerSave(prior=Manual, shown=0,95, saved=null)` lascia `Manual`, perché un importo nullo non conta come cambiamento. `keepsPrintedAmount` è falso, quindi `ManualLineAmount` diventa null. L'importo mostrato torna a `ManualLineAmount ?? PrintedAmount` = **1,32 estratto**, con associazione **`Manual`**.
4. La UI mostra di nuovo 1,32 senza blocco di conferma (`amountAttestationAvailable=false`), senza marcatore e senza «Importo mancante». Alla conferma, 1,32 diventa un'osservazione condivisa attiva.

**Prova (sonda usa e getta su PostgreSQL 18.7, poi rimossa):**

| Variante | Prima | Dopo la digitazione | Dopo lo svuotamento | Fonte | Osservazione |
|---|---|---|---|---|---|
| opzione `false`, riga `Verified` | `Verified` 1.32, `avail=True` | `Manual` 0.95 | `Manual` **1.32**, `avail=False` | `Published/Eligible` | attiva, comparabile **1,3200** |
| opzione `true`, riga `Conflict` | `Conflict` 1.32, `avail=True` | `Manual` 0.95 | `Manual` **1.32**, `avail=False` | `Published/Eligible` | attiva, comparabile **1,3200** |

La seconda riga mostra che il difetto esiste già in `eligibility-v2` su `dev`: una riga `Conflict` (R1/R3) arriva così al mercato anche con l'opzione accesa. La UI non impedisce di salvare una riga prodotto senza importo (`receipt-detail.ts`, `save()`, con `decimal('')` che restituisce `null`). Il passaggio dalla UI è quindi plausibile, ma l'ho dedotto: nel browser non l'ho percorso.

**Correzione proposta:** quando il salvataggio svuota l'importo e quello mostrato torna al `PrintedAmount` estratto, l'associazione non può restare `Manual`, né `Attested` se il valore stampato è diverso da quello attestato. Esempi:
- Fail-closed minimo: `savedAmount is null && prior.ManualLineAmount is not null && prior.PrintedAmount is not null` dà `Unverified`. La riga torna attestabile e trattenuta in entrambe le modalità.
- Alternativa più precisa: conservare l'associazione dell'estrazione (colonna o valore derivato) e ripristinarla.

Va aggiunto un test d'integrazione con questo scenario nelle due modalità. Va anche corretta l'invariante del runbook §13 e di `AssertOnlyOwnerAmountsPublishedAsync`: «associazione `Manual`/`Attested`» non garantisce che l'importo pubblicato sia quello del proprietario.

### F2 — MEDIA — Uno sconto estratto, mai inserito né attestato, cambia il netto pubblicato di una riga del proprietario (provato; residuo dichiarato nell'addendum)

- `src/backend/bBasket.Api/Market/DiscountFacts.cs` (`For`), `src/backend/bBasket.Api/Market/PriceProjection.cs:267`
- `ReceiptAmountAttestation.OutcomeFor` esclude le righe non prodotto: lo sconto non è nemmeno attestabile con l'opzione `false`.

**Prova (sonda usa e getta):** opzione `false`, riga prodotto `Manual` 3,00 digitata dal proprietario, componente `Discount` −1,80 `Counted`/`General` collegato alla riga (fixture SQL al posto dell'estrazione; la policy non guarda l'origine né l'associazione dello sconto), totale dichiarato 1,20. Risultato: fonte `Published/Eligible`, osservazione attiva con comparabile **1,2000**, `GeneralPromotion`. Un altro workspace la vede con `promo=Any` o `promo=GeneralPromotion`. Con il filtro di default (prezzi regolari) non compare.

Lo sconto è un importo stampato soggetto agli stessi errori di associazione (R1/R3: importo della riga vicina; R2: duplicato, intercettato solo se c'è il totale dichiarato). L'addendum lo dichiara come residuo, ma il testo della richiesta del committente non lo esclude. Le opzioni sono due:
- **(a)** accettarlo esplicitamente come residuo, con questa prova nel registro;
- **(b)** con l'opzione `false`, trattenere le righe che hanno sconti di riga non `Manual`/`Attested` (motivo dedicato) e rendere attestabili le righe sconto.

Raccomando (b) prima di riattivare la condivisione su dati reali, oppure almeno (a) con decisione del committente.

### F3 — MEDIA (UI) — Il marcatore «?» delle righe sospese usa lo stile di errore e inverte la gravità

- `src/frontend/src/app/receipts/receipt-detail.ts:884` (`tone: 'unknown'`), `src/frontend/src/app/receipts/receipt-lines.css:75` (`.state-unknown` = `--color-error`, `--color-error-bg`)

L'handoff lo chiama «marcatore neutro», ma è un cerchio rosso di errore, lo stesso di «Tipo da classificare», cioè di un problema vero. La riga davvero sospetta (`Unverified`/`Conflict`) ha invece un «!» ambra (`state-warn`). Negli screenshot `desktop-1440-details.png` e `mobile-375-list.png` la riga senza problemi è segnata in modo più allarmante di quella sospetta. È incoerente con il resto dell'interfaccia, dove il rosso indica un problema da risolvere, e il colore spinge a «spegnere» il rosso premendo «Confermo l'importo», cioè all'attestazione senza guardare che la sospensione vuole evitare.

Correzione proposta: un tono neutro o informativo (per esempio `--color-info` o il testo secondario, senza fondo di errore), oppure nessun simbolo nella prima colonna, lasciando solo la chip. Anche il blocco della riga sospesa usa lo stesso riquadro giallo di «Importo da verificare»: andrebbe distinto, per esempio con un bordo neutro.

### F4 — BASSA — L'attestazione riguarda solo l'importo, ma il prezzo condiviso dipende anche da quantità e sconti (dedotto)

- `PriceProjection.cs:264` (`Quantity = line.Quantity`, `QuantityKnown = QuantitySource != Unknown`)

Il blocco di conferma dice «Conferma che 1,32 € è l'importo stampato per questa voce. Nessun dato della riga cambia». Il prezzo pubblicato, però, è `NetAmount` (importo meno gli sconti collegati, F2) e il prezzo normalizzato si ottiene dividendo per la **quantità estratta**, che nessuno attesta. Su desktop la colonna Q.tà è troncata («1.0…», visibile in `desktop-1440-details.png`), quindi il proprietario non vede la quantità che sta implicitamente avallando.

Proposta: nel blocco, mostrare il prezzo che diventerà condiviso (quantità × prezzo unitario, sconto collegato, netto) e chiedere di confrontarlo con la foto. In alternativa, documentare che la quantità resta fuori dall'attestazione.

### F5 — BASSA (UI e testi) — Diciture incoerenti e righe sospese nelle revisioni pubblicate

- `receipt-lines.html:77`: la chip mobile dice «Prezzo da confermare», il blocco dice «Importo da confermare per i prezzi condivisi». «Prezzo da confermare» da solo suggerisce che lo scontrino abbia un prezzo da correggere: meglio «Da confermare per i prezzi condivisi» o «Prezzo condiviso: da confermare».
- Nella vista di una revisione pubblicata, `amountAttestationAvailable` è `true` e il blocco compare in modalità `readonly` con il testo «…solo se lo confronti con la foto e lo confermi», senza pulsante e senza dire che serve una rettifica. Il motivo in `price-text.ts` («rettifica lo scontrino…») lo spiega, il blocco no.
- Il testo «Lo scontrino si conferma anche senza» e la domanda «Hai controllato la foto?» sono adeguati e non invitano a confermare alla cieca. Non c'è scorciatoia da tastiera né attestazione di massa (verificato: `attestLine` è legato solo al pulsante per riga).

### F6 — INFO — Documentazione e copertura

- Handoff dello sviluppatore: «marcatore neutro "?"» è inesatto (F3). Runbook §13, voce «Verifica»: l'invariante SQL non basta (F1).
- La fixture dei test (`IdentityHttpTests.cs`) imposta l'opzione a `true` per tutta la suite. Il percorso di produzione (`false`) è coperto solo dai test dedicati, con l'interruttore condiviso modificato in `try/finally`. Va bene finché le classi della collection `IdentityDatabase` restano sequenziali; non è un difetto, è un limite da sapere.
- `--migrate`: `ValidateOnStart` non si applica (l'host di migrazione non viene avviato). Un valore non booleano fa fallire `migrate` solo se il backfill valuta almeno una fonte. In ogni caso l'API rifiuta l'avvio, quindi l'esito resta chiuso. Comportamento accettabile.

## Verifiche con esito favorevole

| Ipotesi d'attacco | Esito | Tipo |
|---|---|---|
| Altri scrittori di fonti `Published` o di osservazioni attive (SQL, EF, merge, relink, reinstate, backfill, migrate, «Rivaluta», grant) | Nessuno oltre `PriceProjection.ReevaluateAsync`. Gli `INSERT`/`UPDATE` su `pricing.price_observations` stanno solo lì. `MarketQuery` richiede una fonte `Published` con autorizzazione corrente | letto (grep su tutto `src/backend`) |
| L'estrazione o la rielaborazione producono `Manual`/`Attested` | No: `ReceiptExtractionMapper` produce solo `NotAssessed`/`Verified`/`Unverified`/`Conflict`; la rielaborazione crea righe nuove | letto |
| Un risalvataggio identico promuove la riga | No: `AfterOwnerSave` confronta decimali (1.32 = 1.320) e la vista formatta con lo stesso numero di decimali con cui il valore è salvato (`numeric(18,2)`, `F2`). Una virgola italiana è normalizzata dal client e il server non vede differenze | letto, coperto dai test PR |
| Una modifica di quantità, unità, descrizione, prodotto o tipo promuove la riga | No: l'associazione dipende solo dall'importo | letto |
| La UI ricalcola l'importo (quantità × prezzo) | No: nessun ricalcolo automatico; `addLine` crea una riga vuota | letto |
| Righe aggiunte | Una riga nuova con importo diventa `Manual` solo se il proprietario la digita (o se un client API invia l'importo: è comunque la parola del proprietario). Nessun «duplica» o «dividi» nella UI | letto |
| Attestazione concorrente a una modifica | `If-Match` sulla versione della bozza, lock `FOR UPDATE` di scontrino e bozza, idempotenza legata a riga e versione attesa: chi arriva secondo riceve 412 | letto (preesistente) |
| Isolamento fra workspace dell'endpoint esteso | `LockReceiptAsync`/`LockDraftAsync` filtrano per `workspace_id`; test PR `…cannot_attest_another_workspace_line` | letto + test PR |
| Conferma `Discrepancy` | `Ineligible/ReceiptDiscrepancy` prima di ogni altro controllo | letto |
| `Verified` storico / `NotAssessed` | Trattenuti; attestabili su una bozza di rettifica (la copia dello snapshot conserva l'associazione) | letto + test PR |
| Primo `--migrate` sui dati esistenti | `BackfillAllAsync` rivaluta tutte le fonti vive dei workspace autorizzati e disattiva le osservazioni nate da righe `Verified`/`NotAssessed`, compresi gli importi digitati prima di ADR-36 (anch'essi `NotAssessed`: più restrittivo, sicuro). Se si avvia solo `api` senza `migrate`, le vecchie osservazioni restano attive fino al primo trigger (il runbook lo dice) | letto + prova CLI dello sviluppatore |
| Opzione `true` uguale a prima | `Decide` salta solo il nuovo controllo; `OutcomeFor(…, true)` = vecchio `Attest`; `amountAttestationAvailable` = vecchia condizione `Unverified`/`Conflict` (anche senza importo e anche non prodotto); `isFlagged`/`lineState` identici | letto + test PR |
| Default sicuro su compose e release | `PricePublication__TrustExtractedAmounts: ${BBASKET_PRICE_TRUST_EXTRACTED_AMOUNTS:-false}` su `migrate` e `api` in entrambi i file. `:-` tratta come assente anche la variabile vuota; `environment` prevale su `env_file` | letto |
| Opzione modificabile dal pannello o da API | No: nessun provider di configurazione da database; solo variabili d'ambiente e file in `/run/secrets` del deploy | letto |

## Sonde eseguite

Ho scritto due file di test non tracciati, copie delle classi `MarketPriceTests` e `PriceGatingTests` con un test in più ciascuna, e li ho rimossi dopo l'esecuzione. Database: PostgreSQL 18.7 usa e getta `bbasket-pubreview-pg` su 127.0.0.1, fermato (`--rm`) a fine lavoro.

| Sonda | Comando | Exit | Esito |
|---|---|---|---|
| F2 sconto estratto | `dotnet test tests/bBasket.Api.Tests --filter "FullyQualifiedName~ZzPubReviewProbe.ZzProbe"` | 0 | `Published/Eligible`, comparabile 1,2000 `GeneralPromotion` |
| F1 svuotamento importo (2 varianti) | `dotnet test tests/bBasket.Api.Tests --filter "FullyQualifiedName~ZzPubReviewGatingProbe.ZzProbe"` | 0 | 2/2: `Manual` 1.32 pubblicato in entrambe le modalità |

Non ho rieseguito la suite completa, già verde sullo stesso SHA (1326/1326). Non ho verificato F1 nel browser e non ho controllato il tema scuro.

---

## Ri-review delle correzioni (2026-12-10, delta `659a0cc..77ddf57`)

- Oggetto: correzioni `cf860ae`, `2c9a221`, `91b0070`, `da603c7`; merge di `origin/dev` `d25318e` in `77ddf57`, che porta i test di integrità della PR #5. Ho letto anche `2e9f291` (solo `DECISIONS.md`, conferma del committente).
- Il committente ha confermato che, durante la sospensione, le righe scontate restano non condivise.

### Verdetto aggiornato: **APPROVE WITH RESIDUALS**

F1, F3, F4 e F5 sono chiusi. F2 è chiuso per gli sconti, ma ho trovato un percorso equivalente non coperto: un arrotondamento collegato alla riga (N1, media). Non lo ritengo bloccante, perché richiede che l'estrazione colleghi un `Rounding` contato a una riga prodotto. Va però chiuso prima di affidarsi ai prezzi condivisi su dati reali, con la stessa regola già scelta per gli sconti.

### Esito dei rilievi precedenti

| Rilievo | Esito | Prova |
|---|---|---|
| F1 importo svuotato | **Chiuso.** `AfterOwnerSave` riporta una riga `Manual`/`Attested` svuotata a `Unverified` (`NotAssessed` se non c'è importo stampato). `LineAmountAssociations.Effective` legge come `Unverified` lo stato vecchio (`Manual` senza importo del proprietario ma con un importo stampato). È usato da proiezione, attestazione, vista della riga, salvataggio del proprietario e revisione delle anomalie. Gli altri lettori del valore grezzo sono innocui: la copia dello snapshot conserva il valore memorizzato, che `Effective` rilegge; l'audit di `LinkAmountAttestationsAsync` cerca solo `Attested`; l'estrazione non scrive mai `Manual`. | Sonda: stato vecchio iniettato su una bozza, opzione `false` e `true`. Vista `Unverified`, attestabile. Conferma → `PendingReview/AmountAssociationUnverified`. Rettifica + risalvataggio identico → ancora `Unverified`. Conferma della rettifica → `PendingReview`. 0 osservazioni attive |
| F2 sconti di riga | **Chiuso per gli sconti** (decisione confermata). Con `false` la riga va in `PendingReview/DiscountPublicationSuspended` e l'attestazione risponde 409. Gli sconti di documento non attribuiti restano `AttributionUnknown`. Gli sconti `IncludedInOther` non entrano nel netto. Gli sconti personali di documento non hanno riga e non toccano il netto | Sonda: `Discount` −1,80 contato sulla riga → `DiscountPublicationSuspended`, mercato vuoto |
| F3 tono del marcatore | **Chiuso.** «i» `state-info` (contorno grigio, testo blu, nessun fondo); blocco con bordo informativo su fondo neutro; la riga sospetta resta ambra | `fix-desktop-1440-A.png`, `fix-mobile-390-A-list.png` |
| F4 prezzo condiviso | **Chiuso**, salvo N1. `sharedPrice` (importo, quantità se la fonte è nota, unità) coincide con l'osservazione pubblicata | Sonda: riga `Verified`, quantità stampata 2, importo 3,00 → `sharedPrice {3.00, 2, piece}`; attestazione 200; osservazione comparabile 3,0000, quantità 2, prezzo unitario 1,50 |
| F5 diciture | **Chiuso.** Chip e titolo unificati («Prezzo condiviso: da confermare»); modalità `published` che indica la rettifica; nota per la riga con sconto senza pulsante | lettura + screenshot |

Nota: con `true` il comportamento non è più identico in tutto a `eligibility-v2`. Le righe nello stato vecchio di F1 (`Manual` che mostra l'importo estratto) ora restano private anche con l'opzione accesa. È la correzione voluta di un difetto preesistente, dichiarata nell'addendum, e va bene così. Per ogni altra riga la decisione non cambia.

### N1 — MEDIA (nuovo; meccanismo preesistente, non coperto dalla regola F2) — Un arrotondamento estratto collegato alla riga cambia il netto pubblicato

- Origine nell'estrazione: `src/backend/bBasket.Infrastructure/Extraction/ReceiptExtractionMapper.cs:304`. Un aggiustamento `Rounding` con `LineSequence` riceve `LineVersionId` della riga prodotto, con inclusione `Counted`.
- Calcolo del netto: `src/backend/bBasket.Domain/Receipts/ReceiptLedger.cs:214`. Il netto della riga somma **tutti** i componenti contati della riga, di qualunque tipo.
- Regola F2: `src/backend/bBasket.Api/Market/DiscountFacts.cs:32,40,46` e `src/backend/bBasket.Domain/Pricing/PricePublicationPolicy.cs:163` leggono solo `Base`/`Discount`. Un `Rounding` non rende la riga «scontata» e quindi non la trattiene.
- `sharedPrice`: `src/backend/bBasket.Api/Receipts/ReceiptDraftLines.cs:253` mostra `ManualLineAmount ?? PrintedAmount` e ignora i componenti. Su una riga attestabile con un arrotondamento collegato, il prezzo annunciato prima della conferma (3,00) è diverso da quello pubblicato (1,20). Questo è dedotto dal codice; il percorso di pubblicazione è provato.
- **Prova** (sonda usa e getta, opzione `false`): riga prodotto `Manual` 3,00, `Rounding` −1,80 `Counted` sulla riga, totale 1,20. Vista: `sharedPriceHeldForDiscount=false`. Conferma: `Published/Eligible`, osservazione attiva con comparabile **1,2000**, classificata **`Regular`**, visibile a un altro workspace **con il filtro di default**. La variante identica con `Discount` è invece trattenuta.
- Un modello che classifica uno sconto come `Rounding` (o che collega alla riga sbagliata un arrotondamento di documento, meccanismo R1/R3) supera quindi la regola F2. Il prezzo esce persino come prezzo regolare.
- **Correzione proposta:** con l'opzione `false`, trattenere ogni riga prodotto il cui netto dipende da un componente contato della riga diverso dal suo `Base`. In pratica `DiscountedLines` va esteso a tutti i tipi, oppure si confronta `NetAmount` con l'importo della riga: se il netto differisce dall'importo mostrato o attestato, la riga resta privata. Allineare `sharedPrice` al netto oppure nasconderlo nello stesso caso. Con `true` resta il comportamento `eligibility-v2`: è un tema a parte, preesistente.

### Residui che restano (accettati o fuori perimetro)

- Il prezzo unitario stampato è salvato nell'osservazione come dato informativo e non è esposto dal mercato (come indica l'handoff dello sviluppatore). Non l'ho verificato oltre la lettura.
- Test fixture: l'opzione resta `true` per la suite intera (F6, invariato).

### Test eseguiti sull'albero unito (`77ddf57`)

| Comando | Ambiente | Exit | Esito |
|---|---|---|---|
| `dotnet test tests/bBasket.Api.Tests --filter "FullyQualifiedName~Extraction.Integrity\|…~PriceGating\|…~MarketPrice\|…~PricePublication\|…~ReceiptAmountIntegrity\|…~PriceSourceAdvice\|…~EvOpsReview\|…~SpendingAndPriceDiagnostics"` | .NET 10 SDK, PostgreSQL 18.7 usa e getta `bbasket-pubreview-pg` | 0 | 222 superati, 0 falliti, 26 ignorati: tutti `Skip = IntegrityDefects.R1/R2/R3/W1/S*`, i difetti noti marcati dalla PR #5. Nessun conflitto semantico fra i test di integrità e la sospensione |
| Sonde di ri-review (2 file di test non tracciati, poi rimossi): arrotondamento/sconto di riga, stato vecchio + rettifica in entrambe le modalità, `sharedPrice` contro l'osservazione | idem | 0 dopo un tentativo fallito (fixture della quantità senza prezzo unitario coerente: 422 `confirmation_requires_review`) | come descritto sopra |

Non ho eseguito la suite completa (la CI della PR la esegue). Non ho verificato la UI nel browser di persona: mi sono basato sugli screenshot dello sviluppatore (`fix-*.png`) e sulla lettura del codice. Tema scuro non verificato.
