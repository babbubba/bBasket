# Routing dei coding agent — operativo, Slice 01

Baseline funzionale 3.4 invariata. Questo documento riguarda Codex, non i quattro specialisti runtime su Sparky. Il coordinatore è la sessione principale, preferibilmente Astra Medium; Sol Medium se Astra non disponibile o per coordinamento ordinario. Non fare implementazione sistematica col coordinatore: i subagenti realizzano task READY; coordinator decide, congela contratti, integra, verifica gate e handoff. Eccezioni: operazione banale con overhead superiore o subagenti non supportati (registrare, procedere serialmente). Nessun task assegnato prima di autorizzazione e prerequisiti.

## Modelli e profili
Catalogo documentato al 2026-11-29, non prova dell'accesso del client locale: https://learn.chatgpt.com/docs/models ; https://learn.chatgpt.com/docs/model-selection ; https://learn.chatgpt.com/docs/agent-configuration/subagents ; https://learn.chatgpt.com/docs/pricing .
| Profilo | ID candidato | Effort iniziale | Uso |
|---|---|---|---|
| coordinator/expert-reviewer | gpt-6.2-astra | medium, high per rischio | architettura, gate, criticità |
| worker-standard | gpt-6.2-sol | medium | sviluppo generale |
| worker-complex | gpt-6.2-sol | high | concorrenza, sicurezza, integrità, debugging |
| visual-specialist | gpt-6.1-terra | medium | UI/screenshot/browser, non parser vision runtime |
| worker-light | gpt-6-luna | medium, high per coding circoscritto | scaffolding, DTO, inventory, smoke, modifiche meccaniche |
T01 rileva ID/effort realmente disponibili (anche gpt-6.1-sol se 6.2 assente), confronta prezzi/limiti effettivi senza inventare equivalenze, pin solo valori verificati. Fallback a modello compatibile disponibile, motivato; se non si può selezionare modello per spawn, profili nativi verificati o seriale, non fingere routing. Evitare eredità Astra: default subagenti Sol disponibile; richiesta esplicita per ogni assegnazione. Dal 2026-12-02 il costo non è un vincolo: scegliere modello ed effort per complessità e criticità, senza tetti di spesa; high/extra high/max e modelli superiori ammessi per lavoro complesso o critico (sicurezza, integrità, architettura). Effort low solo per operazioni meccaniche. Il rework evitabile resta da evitare.

## Matrice iniziale (raccomandazioni, non assegnazioni effettive)
| Task | Modello | Effort | Motivazione / review |
|---|---|---|---|
| T01 | Luna | Medium | Inventario e controlli; coordinator bootstrap/acceptance |
| T02 | Sol | High | Vision reale, SDK, protocollo e capability |
| T03 | Sol | Medium | Android/HTTPS; Terra solo osservazioni visive |
| T04 | Sol | High | Contratti e decisioni; Astra review/chiusura G0a |
| T05 | Luna | High | Skeleton su contratti congelati |
| T06 | Sol | Medium | Skeleton UI; Terra screenshot se serve |
| T07 | Sol | High | Migrazioni, vincoli e FK |
| T08 | Sol | High | Identity e isolamento; Astra review mirata |
| T09 | Sol | Medium | Storage, SkiaSharp, asset Linux |
| T10 | Sol | High | Quartz, retry/recovery/generation; Astra review mirata |
| T11 | Sol | Medium | Compose e CI |
| T12 | Sol | High | Harness, provider/config; Luna per DTO definiti |
| T13 | Sol | Medium | Upload/manuale, scheduling gap |
| T14 | Sol | High | Vision multi-layout, raw e coverage |
| T15 | Sol | High | Ledger; Astra review |
| T16 | Sol | High | Revisioni, void e fencing; Astra review |
| T17 | Sol | Medium | UX review; Terra verifica visiva |
| T18 | Luna | High | Smoke E2E su percorso già pronto; Sol per debugging |
| T19 | Luna | High | Anagrafiche bounded; Sol per conflitti identità |
| T20 | Sol | Medium | Catalogo e tassonomia |
| T21 | Sol | High | Alias e collisioni |
| T22 | Sol | Medium | ProductResolver |
| T23 | Sol | Medium | MerchandiseClassifier |
| T24 | Sol | High | Curatela, auth/revoke; Astra review mirata |
| T25 | Sol | High | Routing, checkpoint e budget; Astra review |
| T26 | Sol | Medium | Catalog UI/admin; Terra verifica visiva |
| T27 | Sol | High | Decimal e basi comparabili |
| T28 | Sol | High | Pubblicazione/revoca; Astra review |
| T29 | Sol | Medium | Storico spesa/mercato |
| T30 | Sol | Medium | Nutrizione manuale/schema |
| T31 | Sol | Medium | NutritionExtractor; High se complesso |
| T32 | Sol | Medium | Nutrition UI; Terra verifica visiva |
| T33 | Luna | High | Smoke/eval; Sol per analisi non banale |
| T34 | Sol | High | Security/restore; Astra review |
| T35 | Sol | Medium | Android/regressioni; Terra screenshot |
| T36 | Luna | Medium | Raccolta evidenze; Astra verifica, committente accetta |

Per task semplici dentro un task Sol, Luna può eseguire sottotask circoscritto Txx.n con contratto congelato; evitare microdeleghe senza beneficio. Terra soprattutto per screenshot/UI, non assumere superiore a Sol per coding. Review dedicate con subagenti indipendenti per architettura, sicurezza, qualità del codice e test, anche su ogni task non banale: verificano invarianti e diff, non sono seconda implementazione. Le raccomandazioni di modello/effort della matrice sono un minimo, alzabili per complessità. T01 bootstrap è del coordinatore (Luna inventario); T36 accettazione umana G6 obbligatoria. I gate canonici e dipendenze in spec 08 e board prevalgono.

## Scheduling
1. Coordinator individua READY da board e gate, sceglie task critico per M2 prima possibile. Se utile raggruppa task correlati nello stesso worker con handoff per ogni task; nessuna dipendenza saltata.
2. Valuta rischio/complessità, sceglie modello+effort espliciti, annota motivo; task packet contiene puntatori, contratti, acceptance, scope, owner e lock. Non trasmettere storia completa se disponibile contesto indipendente.
3. Parallelizzare il lavoro indipendente con ownership distinta (nessun tetto fisso di subagenti), nessuna delega ricorsiva; ridurre per conflitti di ownership/lock o limiti hardware. In M0 T02/T04 paralleli dopo T01, T03 differito a M6, contratti/risorse non sovrapposti; G0a/G0b come spec 08. In M1 separare backend/frontend; in M2 AI/API/UI secondo dipendenze; M4/M5 paralleli dopo G3.
4. Subagente esegue e verifica; persist handoff individuale anche se fallito, cancellato o senza modifiche. Coordinator recupera fisicamente i file, review diff, test mirati, integra in dev, aggiorna board/LATEST e chiude agente non necessario.
5. Se primo tentativo fallisce, distinguere problema ambientale/permesso/contratto da capacità modello. Non fare retry ciechi: Luna→Sol medium/high→Astra, saltando livelli quando la complessità lo giustifica; per errore ambiente risolvere blocker, non escalation. Trasmettere solo diff, errore e checkpoint. Fermarsi davanti a blocker reale/gate/rischio materiale o operazione non autorizzata.
6. Registrare modello richiesto/effettivo, effort, sessione, task/subtask, branch, risultato, escalation e metriche solo se esposte; Unknown/NOT AVAILABLE altrimenti. Non confondere token cached con token aggiuntivi o duplicare totale parent+child. Metriche solo informative; ridurre parallelismo solo per conflitti di ownership o overhead di coordinamento reale.
