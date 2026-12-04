# OR11 — decisioni del coordinatore sulle review (architettura, sicurezza)

Review: [architettura](20261204-OR11-review-architecture.md), [sicurezza](20261204-OR11-review-security.md). Nessun critical/high. Pacchetto OR11-fix sul branch `fix/or11-review`, prima della release v0.1.0-beta.3.

| Rif. | Decisione |
|---|---|
| M1 (entrambe): snapshot non aggiornato dopo il commit | L'istantanea in memoria si costruisce dalle righe già lette nella transazione (o rilettura con `CancellationToken.None`); qualsiasi errore dopo il commit invalida l'istantanea, così la lettura successiva ricarica dal DB. Test: annullamento tra commit e applicazione, poi chiamata OpenRouter con la nuova policy e GET con la nuova versione |
| Audit dopo il commit (sicurezza LOW) | Eventi 7101/7102 registrati subito dopo `CommitAsync`, indipendenti dall'applicazione; Warning all'avvio se la modalità effettiva è permissiva. Tabella di audit durevole: non ora (fuori scope, ADR-34 usa i log) |
| M2 / LOW: `data_policy` nullo su timeout/annullamento dopo l'invio | Policy registrata al momento dell'invio, dalla stessa istantanea di connessione; i percorsi di completamento e di abort del ledger la scrivono ogni volta che la chiamata è partita. Test con provider bloccato oltre la scadenza dell'harness. Aggiornare il residuo in ADR-35 |
| Proprietà JSON duplicate | `AllowDuplicateProperties = false` sui corpi delle impostazioni admin; test |
| Catalogo errori frontend | `ai-provider-card` usa `explainProblem` di `shared/problems.ts` con `ProblemContext`; resta locale solo l'instradamento ai campi |
| Accessibilità card | Niente `role="radiogroup"` né `aria-label` sui radio; suggerimento con `aria-describedby`; casella di conferma descritta dall'avviso |
| Test mancanti | (c) `GET /admin/ai/usage/calls` espone `dataPolicy`; (d) fence end-to-end con `RunForJobAsync`/`RunReservedAsync` dopo un cambio di modalità; più i test sopra |
| INFO processo singolo | Documentare in ADR-35 l'assunto di un solo processo API; nessun polling ora |
| INFO avviso ai proprietari degli scontrini | Accettato per installazione personale (ADR-35); resta OR-G4 |
