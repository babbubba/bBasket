# Handoff 20261201 / X2-A / subagent (analisi trascrizione e ricostruzione OTSL)

- Timestamp UTC: 2026-12-01 (sessione pomeridiana)
- Parent session ID / task packet path: coordinatore X2; brief privato condiviso in `%LOCALAPPDATA%\bBasket\private\pipeline-20261201\BRIEF.md` (fuori Git)
- Handoff file destination and transfer to coordinator (source + canonical path): `docs/handoffs/20261201-X2-A-transcription.md` nel worktree `bBasket-x2`; il coordinatore lo integra
- Active lock paths / claimed UTC: nessuno (fase 1, sola lettura)
- Autore/role: subagente analisi
- Requested / actual model ID and effort: Unknown (non esposto) / Unknown
- Escalation / delegation count: nessuna / 0
- Usage metrics: NOT AVAILABLE per l'agente; chiamate Sparky registrate sotto
- Branch/worktree, start HEAD, end HEAD: `feature/x2-acquisition-fixes`, `02ac785`, nessuna modifica tracciata (solo questo file)
- Assigned task, R IDs, gate, owner: X2-A, analisi causa disallineamento tabella; nessun gate
- Stato proposto: REVIEW (analisi completa; correzione NON implementata)
- Handoff precedenti consultati: nessuno (brief privato)
- Spec/ADR e versione consultate: AGENTS.md (baseline 3.4); sorgenti Extraction/Ai citati sotto

## Scope e risultato
Obiettivo: stabilire in quale stadio, dalla foto ai frammenti canonici, nasce il disallineamento descrizione/IVA/prezzo di una tabella scontrino (foto reale del reclamo, 1080x1920, un solo segmento). Non-scope: qualsiasi modifica al codice.

Fatti verificati (riproducibili; i dati grezzi sono solo nella cartella privata `...\pipeline-20261201\A\`):
1. Immagine inviata: riprodotta con il vero `ReceiptImageDecoder` (SkiaSharp 4.158.0) da un progetto temporaneo fuori repo; SHA-256 e lunghezza identici all'immagine derivata della bozza. Un solo segmento, nessun crop (`ReceiptExtractionTiles.Crop` restituisce l'immagine intera).
2. Richiesta: un solo turno utente [istruzioni `receipt-layout-v1`, immagine JPEG], temperatura 0, `max_tokens` 4096, `enable_thinking=false` (DisableThinking del profilo). La replica Node dà esattamente i token del log di produzione (2492 in / 1000 out) e risposte byte-identiche in 3 esecuzioni: il comportamento e' deterministico, non e' variabilita'.
3. Il modello trascrittore emette nella tabella OTSL un numero di righe sbagliato e valori slittati: la riga di descrizione di un articolo (il sacchetto) manca, l'intestazione delle colonne importi e' nella prima riga dati, i valori IVA/prezzo di due articoli sono sulla riga di annotazione che li segue, e una descrizione e' spezzata nel punto sbagliato tra due celle. Le due colonne hanno lunghezze diverse e i difetti si compensano dal quarto articolo in poi.
4. Il parser e' fedele: eseguendo il vero `ReceiptLayoutReader.Parse` sulla risposta grezza si riottengono esattamente i frammenti L1..L36 della bozza (testo e bbox). Nessuno slittamento e' introdotto dal parser: ogni riga OTSL diventa una riga, le righe duplicate consecutive sono conservate, le celle `<ecel>` vuote spariscono ma non fanno slittare altre righe. Il parser contribuisce a: perdita della struttura a celle (non si puo' rilevare l'incoerenza), geometria a ripartizione uniforme su un box tabella gia' errato, intestazione fusa con la prima riga come nell'output del modello.
5. Geometria LFM: su immagine alta 1080x1920 le y sono errate fino a ~0,07 nella zona intestazioni/tabella (il box tabella parte a 0,334 mentre la prima riga e' a ~0,26) e corrette in fondo; su tile/ritagli con altezza <= ~1,4x larghezza (verificati 620, 1000, 1080, 1512 px) le y sono corrette (<0,01). Il difetto della tabella dipende anche dal formato: a 620 px di altezza la tabella e' perfetta, a 1000 px il modello emette `list` corretta, a 1080 px emette regioni separate per colonna e perde un prezzo, a 1512 px perde l'importo del totale.
6. L'importo del totale complessivo manca gia' nella trascrizione LFM: il box della regione-etichetta termina prima dell'importo e il modello lo omette (immagine intera e tile da 1512). Compare in ritagli da 620/1000/968 px. Quindi la causa e' del modello, non dell'assemblatore. Lo stesso modello su stesso scontrino con piu' righe (altra foto della stessa catena, 1080x1920) produce OTSL a 3 colonne coerente con `<ecel>` per le annotazioni: il difetto e' dipendente dalla foto.
7. Importi sbiaditi: LFM riporta `0,` o inventa `0,0` / `0,94` secondo il formato; Qwen3.5 con un prompt generico riporta `0,99` (valore coerente con la quadratura ma non letto); con un prompt dedicato su ritaglio stretto riporta `0,?` per entrambe. Un importo sbiadito non va accettato da un solo lettore.

Incompleto / non tentato: nessuna correzione implementata (richiesto); nessuna verifica dei risultati proposti su R1/R3 con la modifica (richiede codice): R1 e R3 hanno altezza 1,33x larghezza e restano un solo segmento nella modifica proposta, quindi non sono toccate dal cambio del piano segmenti; le loro trascrizioni native sono state rieseguite (vedi tabella) e rileggono pulite (R1 tabella a una cella per riga con `<lcel>`, R3 regioni di testo per riga, con prezzo in regione separata associato per geometria).

Criteri: causa per stadio con evidenza PASS; chiamate Sparky documentate PASS (25 chiamate, budget rispettato); proposta con fixture e ownership PASS; implementazione NOT RUN (fuori scope).

## Chiamate Sparky (25)
Tutte con temperatura 0, thinking disabilitato, esito http 200 salvo indicazione. Input in token / output in token / durata.

| Id | Modello | Contratto / prompt | Immagine | Token in/out | ms | Esito |
|---|---|---|---|---|---|---|
| 1-3 | LFM2.5-VL-3B | `receipt-layout-v1` nativo | derivata intera, foto del collaudo | 2492/1000 x3 | 15407 / 13819 / 13806 | risposte identiche; tabella slittata, totale senza importo |
| 4-8 | LFM2.5-VL-3B | `receipt-layout-v1` nativo | R1..R5 derivate intere | 1960/558, 2492/848, 1960/1961, 1960/1757, 2492/1596 | 8843 / 12305 / 26996 / 25322 / 22381 | R1 tabella 1 cella/riga, R2 tabella a 3 colonne ben formata, R3 regioni di testo, R4 tabella a 4 celle con 3 `<lcel>` sulle annotazioni, R5 tabella con intestazione fusa nella prima riga |
| 9 | LFM | nativo | ritaglio tabella 1080x620 | 1978/529 | 7978 | tutte le righe corrette, totale presente, importi sbiaditi troncati |
| 10 | LFM | prompt solo trascrizione per righe | intera | 2394/450 | 7139 | righe e totali corretti, nessuna geometria, importi sbiaditi troncati |
| 11 | Qwen3.5-35B-A3B | `text | vat | amount` | ritaglio tabella | 774/286 | 8491 | righe corrette, importi sbiaditi inventati (0,99) |
| 12 | Qwen3.5 | idem | ritaglio totali/pagamenti | 400/57 | 1392 | totale e pagamenti corretti |
| 13-15 | LFM | nativo con "niente tabelle" / nativo | intera; ritaglio 1080x1000 x2 | 2511/1000, 1471/657, 1452/657 | 15208 / 9493 / 9348 | il prompt "niente tabelle" non cambia nulla; ritaglio 1000 px: `list` corretta, totale presente |
| 16-18 | LFM | nativo | tile 1080x1080, 1080x968, 1080x1512 | 1468/871, 1452/568, 1960/664 | 12327 / 8189 / 9966 | tile 1080: colonne in regioni separate e un prezzo perso; tile 1512: righe ok, totale senza importo |
| 19 | Qwen3.5 | prompt per righe | intera | 2129/541 | 10661 | righe, totali e pagamenti completi; importi sbiaditi inventati |
| 20 | Qwen3.5 | idem + bbox per riga | ritaglio tabella | 807/621 | 10787 | bbox uniformi a passo costante (inventati), non utilizzabili |
| 21-22 | gemma-4-26B-A4B, mistral-small-3.2-24b | idem | ritaglio tabella | - | 16824 / 18450 | HTTP 500: il server non ha il proiettore multimodale (immagini non supportate) |
| 23 | Qwen3.5 | importo sbiadito, `?` per cifre non visibili | ritaglio 2160x160 | 419/42 | 4363 | `0,?` per entrambe (onesto) |
| 24-25 | Qwen3.5 | prompt per righe | R4, R5 intere | 3161/1007, 2129/1201 | 19697 / 47069 | righe coerenti; piu' lenta della tabella LFM solo su R5 |

Altri modelli: l'elenco `/v1/models` contiene diversi modelli Qwen3.6/3.8 e Inkling non provati; nessuno e' stato installato.

## Modifiche
Nessuna al repository salvo questo file. Strumenti temporanei fuori repo nella cartella privata `A\` (progetti `derive` e `reader` che compilano i sorgenti reali, `call.mjs`, prompt, risposte grezze).

Proposta (non implementata), per decisione del coordinatore:
1. `Extraction/ReceiptLayoutReader.cs`: parser OTSL a celle. Per ogni riga tabella: `Cells` esplicite (stringa vuota per `<ecel>`), tag `<ched>/<rhed>` come intestazione, `<lcel>/<ucel>/<xcel>` come celle unite (testo non duplicato), `<srow>` come riga di sezione; una cella con testo senza cifre in una colonna prevalentemente numerica sulla prima riga dati e' una cella di intestazione e diventa frammento proprio, non parte della descrizione. Il testo di riga resta quello appiattito attuale per compatibilita'. Geometria: ripartizione uniforme segnalata come stimata, per-riga reale solo se arriva da regioni separate. Righe di annotazione senza importi conservate come frammenti propri (gia' cosi'). Nessuna deduplica.
2. `Ai/AiTypes.cs`: `AiLayoutLine` guadagna campi additivi opzionali `Role` (Text, TableRow, TableHeader), `Cells`, `Origin` (Read, Reread), `BboxEstimated`; `AiReceiptFragment` e relativo JSON persistito guadagnano `Origin`. Consumer: `ReceiptReferenceAssembler.Prepare/Prompt/Assemble`, `ReceiptExtractionWireMapper`, `ReceiptExtractionMapper` (merge overlap) e review UI per mostrare "riletto".
3. Rilettura mirata ("repair") con budget: usa la `RepairReserve` gia' prevista (2 chiamate). Trigger deterministici: anomalie `UncoveredAmount` o `DroppedEvent` dentro una regione tabella, fatto `Total` caduto, somma righe diversa dal totale quando entrambi esistono. Ritaglio = fascia tra frammenti non-tabella piu' vicini con margine, alto circa quanto largo; tabelle alte vengono ritagliate a blocchi. Prompt generico `testo | iva | importo` con `?` per cifre non leggibili; parser deterministico; sostituzione dei soli frammenti della regione con `Origin=Reread`; regola di accettazione importi: due letture accettano un importo solo se uguali, un valore troncato prefisso dell'altro resta anomalia di importo sbiadito (mai accettare da solo un lettore che completa cifre non visibili).
4. `Ai/AiContracts.cs` + enum `AiSpecialist` + `VersionFor`/`RequiresVision` + profilo modelli (specialista aggiunto al modello vision verificato): nuovo contratto testuale `receipt-reread-v1` (le pin sono per specialista e versione, quindi serve un nuovo specialista; richiede aggiornare allowlist/profilo e la migrazione di configurazione se esiste). Eventuale ADR perche' cambia le responsabilita' degli specialisti.
5. `Extraction/ReceiptExtractionTiles.cs`: ritaglio di una fascia arbitraria con margine; opzionale tetto di altezza per segmento (altezza <= 1,4x larghezza) solo se si accetta il costo di 2 chiamate per pagina alta: i test mostrano che migliora la geometria ma non garantisce il contenuto. Non raccomandato come unica correzione.
6. `Extraction/ReceiptExtractorStage.cs` (`HarnessReceiptExtractor`): seconda fase di rilettura dopo `Assemble`, con riserva budget tramite `ReserveCallAsync`.
7. Alternativa piu' robusta ma costosa e da decidere con ADR: lettura per righe di Qwen3.5 sempre come seconda lettura (10-47 s, 2,1-3,2k token in, 0,5-1,2k out) con riconciliazione per riga e geometria da LFM.

## Fixture sintetiche da creare (solo dati inventati)
In `tests/bBasket.Api.Tests` (file nuovo `ReceiptLayoutReaderTests.cs`, e estensioni di `ReceiptReferenceAssemblerTests.cs`):
1. righe identiche consecutive (3 copie): 3 frammenti, 3 box distinti;
2. righe identiche separate da annotazioni;
3. intestazione con `<ched>`, intestazione fusa nella prima riga dati, intestazione in regione `table_caption` separata;
4. celle vuote IVA e prezzo (in mezzo, in fondo) con `Cells` esplicite e senza slittamento delle righe successive;
5. quattro annotazioni senza importo (`<ecel><ecel>` e `<lcel>`);
6. importi sbiaditi: `0,`, `0,?`, lettura e rilettura discordi, prefisso compatibile;
7. righe di altezza non uniforme (annotazioni piu' basse) con geometria uniforme stimata vs regioni separate per colonna associate per sovrapposizione verticale;
8. colonne slittate (descrizioni e valori in numero diverso, valore su riga di annotazione) che devono produrre anomalie e non righe valide;
9. celle unite `<lcel>/<ucel>/<xcel>` e `<srow>`;
10. totale con etichetta senza importo che attiva la rilettura, e il suo ritaglio con `Origin=Reread`;
11. parser del formato di rilettura `testo | iva | importo` con campi vuoti e `?`.
Regressione: layout sintetici gia' esistenti nel test file e le trascrizioni R1/R3 (stesse forme sintetiche, senza testo reale) devono restare invariati.

## Test ed evidenze
| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| Derivazione immagine con `ReceiptImageDecoder` reale (progetto temporaneo) | .NET 10.0.403, SkiaSharp 4.158.0 | 0 | PASS | SHA-256 uguale a quello persistito, 195739 byte |
| Replica richiesta LFM x3 e confronto md5 | Sparky live, Node | 0 | PASS | risposte identiche; token 2492/1000 uguali al log |
| `ReceiptLayoutReader.Parse` reale sulla risposta grezza | progetto temporaneo | 0 | PASS | L1..L36 identici ai frammenti della bozza |
| `ReceiptLayoutReader.Parse` su OTSL sintetico (header, ecel, srow, lcel, duplicati) | idem | 0 | PASS | una riga per riga OTSL, duplicati conservati |
| 25 chiamate Sparky documentate | live | - | PASS | `calls.jsonl` e risposte in `A\` |
Test non eseguiti: suite `dotnet test` (vietata nel worktree condiviso, nessuna modifica al codice). Live, non fake.

## Blocchi/rischi
- Il difetto e' del modello su questa foto e non e' correggibile con un parser: serve rilettura o seconda lettura; ogni rilettura introduce un secondo lettore che puo' inventare cifre sbiadite (osservato).
- Cambiare il piano segmenti ha costo (piu' chiamate, cuciture sulle tabelle) e non risolve da solo: a 1080 px il modello ha perso un prezzo.
- Nota minore: `ReceiptLayoutReader` marca tutta la pagina incompleta se una coordinata supera 1000 anche di 1 unita' (osservato su R5: `page_footer` con ymax 1001); testo non perso, ma anomalia spuria.
- Gemma e Mistral su Sparky non hanno il proiettore multimodale (HTTP 500): non sono alternative.
- Nessuna ownership occupata. Dati reali solo nella cartella privata `A\`; nessun segreto o endpoint scritto qui.

## Ripresa
Prossimo passo atomico: il coordinatore sceglie tra (a) rilettura mirata con budget (proposta 1-6) e (b) seconda lettura sempre attiva (proposta 7, richiede ADR), poi assegna file e fixture sopra. Non rifare: derivazione immagine, repliche LFM e confronti di formato (gia' in `A\`). Checklist: diff reviewed (nessun diff), tests recorded, secrets excluded, handoff persisted, coordinator notified a cura del coordinatore.
