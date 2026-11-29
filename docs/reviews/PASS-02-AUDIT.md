# bBasket — passata 2: audit documentale

Baseline analizzata: [c18ddf0](https://github.com/babbubba/bBasket/commit/c18ddf0b243d4a1e22b9e34dfdbec20fac8ef515), 3.0-draft, 2026-11-29. Rapporto consolidato dalla revisione interrotta dall'approvazione del committente: non un audit indipendente esterno. Esito baseline originaria: non pronta per codice produttivo. Nessuna prova hardware/runtime, verifica versione installata, benchmark o collaudo eseguito. 19 file, 82.279 caratteri, 36 task, 14 requisiti, 7 gate, 99 mapping backlog vs 88 trace (12 mancanti/1 extra); dipendenze/board coerenti. I riferimenti 01–08 indicano docs/spec, Txx backlog originale, ADR register; link immutabili via commit. Le criticità sono raccomandazioni, non difetti di codice (non esiste implementazione).

| Gravità | Numero |
|---|---:|
| Critica | 4 |
| Alta | 16 |
| Media | 14 |
| Bassa | 3 |
| Totale | 37 |

| ID | Gravità | Finding | Riferimenti | Impatto | Correzione proposta |
|---|---|---|---|---|---|
| C-01 | Critica | Identità applicativa e trust boundary indefiniti | 02/07, ADR-10, T08 | VPN non identifica l'utente; rischio cross-tenant e curator bypass. | Autenticazione privata reale, principal→workspace/role e test HTTP A/B. |
| C-02 | Critica | Revisioni, bozze e identità righe ambigue | 03/04, T16 | Reprocess può alterare/sottrarre acquisti pubblicati, riferimenti futuri incerti. | Receipt identity, workingDraftId/publishedRevisionId separati, snapshot immutabili, line identity/lineage. |
| C-03 | Critica | Rappresentazione doppia di sconti/rounding | 03/04/05, T15 | 10−2 può diventare 6 se sconto contato due volte. | Raw fragments distinti dal ledger, Counted/IncludedInOther/Unknown, source uniqueness e decimal. |
| C-04 | Critica | Lifecycle contributi e prezzi incompleto | 03/04/06, T24/T28 | Prodotto sconosciuto confermato non arriva al mercato o crea duplicati. | Proposte private, mapping canonico, bundle approval, pending/withdrawn, scoped relink/revision e re-evaluation idempotente. |
| H-01 | Alta | G0 troppo monolitico | 02/08/AGENTS/BACKLOG | Hardware indisponibile blocca l'intero progetto o fake scambiato per live. | G0a/G0b separati, eccezione fake/manuale esplicita, live obbligatorio per G2/G6. |
| H-02 | Alta | M2 incompatibile con pipeline M3/M4 | 04/05/T16/T18 | Catalogo/mercato richiesti prima di esistere. | Vertical slice M2 personale con unknown e pending source; full routing M3, mercato M4. |
| H-03 | Alta | Codici esercente e vincoli identity | 03/T19–21 | Codici uguali tra chain e formato di altro SKU. | RetailerProductCode scoped distinto da GTIN, composite FK, snapshot merchant. |
| H-04 | Alta | Alias univoco non equivale a identità | 03/05/T21 | Testi generici e shrinkflation non visibile causano match errati. | Discriminante sufficiente, conflict review, format unknown, policy version, correzione rapida. |
| H-05 | Alta | Duplicati logici oltre retry | 02/04/06/T13/T16 | Foto diverse dello stesso scontrino duplicano spesa. | Duplicate decision KeepBoth/MergePages/DiscardDuplicate, idempotency scope/payload hash, privacy. |
| H-06 | Alta | Contratti AI parziali | 03/04/05/T04/T12 | Specialisti e backend interpretano unknown ed evidence diversamente. | Semantic mapping e schema versionati, decimal strings, enum/nullable/evidence/coverage, schema per feature. |
| H-07 | Alta | Long receipts/multi-page | 02/04/05/07/T14 | Resize/truncation perde righe o satura context. | Tiling/page transform, overlap evidence, bounded resource budget, partial flag. |
| H-08 | Alta | Decimal e rounding API/AI/client | 03/04/05/07/ADR-12 | Float e scale incoerenti causano errori fiscali. | Decimal strings, server-side math, EUR cent, precisione e rounding M0, test locale/overflow. |
| H-09 | Alta | Prezzi promo e sconti personalizzati | 03/06/T27–28 | Confronti ingannevoli e ticket trattato come sconto. | Printed/list/realized/comparable separati, attribution status, no prezzo ambiguo. |
| H-10 | Alta | Riproducibilità prezzi normalizzati | 03/06/T27 | Denominatore non documentato, basi incompatibili. | Typed base, numeratore/denominatore, quantità vendita, snapshot e derivation version. |
| H-11 | Alta | Privacy contributi oltre prezzo | 01/03/06/ADR-11 | Alias/label/proposte raw possono esporre privati. | Autorizzazione per tipo, source private, allowlisted global DTO e revoca. |
| H-12 | Alta | Curatela e UX troppo onerose | 01/03/07/T24/T26 | Arricchimenti ripetuti e approvazioni frammentate. | Private pending reuse, bundle approve, bulk preview, esplicito ruolo curatore. |
| H-13 | Alta | API mutation contracts ambiguï | 07/T04/T13/T16 | Upload/retry/confirm inconsistenti e contratti concorrenti. | Staging lifecycle, resource commands, ETag/412 vs conflict/409, OpenAPI freeze per feature. |
| H-14 | Alta | Nutrizione multi-basis e provenance | 03/05/06/T30–32 | Colonne 100g/porzione perse o confuse. | NutritionBasis, values per basis/qualifier, bound/unit, private evidence/version/revocation. |
| H-15 | Alta | Retention, purge e sicurezza blob | 02/03/07/08/T09/T34 | Raw/EXIF/log/backups privati persistono senza regole. | Private original, EXIF-redacted derived, raw off/TTL, authorized download, void vs explicit purge policy. |
| H-16 | Alta | Benchmark specialistico insufficiente | 05/08/T33 | Quadratura può occultare omissioni; metriche senza denominatore. | Pre-register pilot split/metrics, per-stage smoke, A/B fair lookup, frozen holdout, optional C. |
| M-01 | Media | Dipendenze troppo seriali | BACKLOG/08 | Agent parallelism limitato; G4/G5 contraddittori. | T15 e T23 parallelizzabili dopo contract freeze, G4/G5 indipendenti. |
| M-02 | Media | Matrice R/T incoerente | BACKLOG/TRACEABILITY/BOARD | 12 mapping mancanti, 1 extra; tracciabilità non biunivoca. | Rigenerare trace dai task, verificare staticamente. |
| M-03 | Media | Contesto backlog e board | AGENTS/INDEX/WORKFLOW | Backlog 23k chars e crescita handoff. | Indice breve, file milestone/anchor, task packet e active locks. |
| M-04 | Media | Manual fallback incompleto | 01/04/07/T13/T17 | Provider offline rende workflow inutilizzabile. | Manual con/senza foto, retry con diff, preservare edit, same validator. |
| M-05 | Media | Coda troppo complessa/retry budget | 02/05/T10 | Distributed scheduler non necessario; costi retry. | Single worker + lease/fencing, persisted budget, typed partial result. |
| M-06 | Media | Sparky e modello non verificati | 02/05/ADR-13/T02 | Vision capability/licenza/resource unknown. | Gate live effettivo, modello/settings/capacity sanitizzati, no cloud fallback. |
| M-07 | Media | Tassonomia iniziale | 01/03/T20/T23 | Catalogo vuoto/sinonimi e naming confusi. | Seed minimo italiano versionato, canonical names, unknown proposal, curated merge. |
| M-08 | Media | Spesa personale base poco esplicita | 01/06/07/T29 | Catalogo senza misura spesa utente. | Totali due/count per periodo/negozio/valuta e pagamenti separati; no budget. |
| M-09 | Media | Mobile auth/network boundary | 02/07/ADR-01/T03 | Web funziona, Android fallisce o TLS disabilitato. | Real device auth/upload/download, CORS allowlist, secure token/cookie, HTTPS. |
| M-10 | Media | Gate e waiver ambigui | 08/TRACEABILITY/T33–36 | G6 può sembrare green con high defect/NOT RUN. | Explicit PASS/FAIL/BLOCKED, no mandatory/security waiver, stage eval. |
| M-11 | Media | Timezone/currency unknown | 03/04/ADR-12 | Date inventate o confronto valute non coerente. | Printed local date/time nullable where permitted, technical UTC separate, EUR only explicit, market valid store/date. |
| M-12 | Media | Schema upfront vs additive feature | 02/03/T04/T07 | DDL prematuro e cicli moduli. | Freeze invariants, additive migrations, single owner, application orchestration. |
| M-13 | Media | Handoff ownership non persistente | AGENTS/WORKFLOW/BOARD/TEMPLATE | Lock e handoff worktree possono perdersi. | Active sessions/paths/timestamps, transfer and rescue record, board unique writer. |
| M-14 | Media | Cloud readiness futuro | 01/02/06/ADR | Rischio presentare prototipo come pubblico. | Future checklist only: auth/privacy/cost/abuse/store/restore/licensing. |
| L-01 | Bassa | Terminologia disomogenea | 01–08/WORKFLOW | Confusione SKU/product/alias/agent. | Glossario canonico EN code/IT UI. |
| L-02 | Bassa | Indici e ADR poco granulari | INDEX/ADR/BACKLOG | Ricerca e decisioni meno efficienti. | Task anchors e status/date/owner/evidence per nuove ADR; version links in M0. |
| L-03 | Bassa | Stato documentale obsoleto | README/INDEX/LATEST/BOARD | Agent rilegge passata 1. | Versione 3.1-draft, link audit/corrections, passata 4 pending. |

R/T mancanti nel trace originale: R-14/T01,R-03/T04,R-11/T04,R-12/T04,R-09/T07,R-10/T07,R-12/T12,R-03/T16,R-11/T18,R-03/T21,R-06/T24,R-07/T25. Extra: R-02/T26. I 19 file sono indicizzati nel [commit originale](https://github.com/babbubba/bBasket/tree/c18ddf0b243d4a1e22b9e34dfdbec20fac8ef515); riesame include README/AGENTS/index, 8 spec, ADR, backlog/board/trace/workflow, handoff latest/template/evidence.

Confermati stack Angular/Ionic/Capacitor (da testare su device), .NET/PostgreSQL/modular monolith, global catalog/pricing e private receipts, AI specialists deterministic, MAF optional, PG queue e storage abstraction. Nessuna riscrittura stack. Correzioni C-01…04 approvate esplicitamente; passata 3 integra le restanti come design/proposte. Non dichiarare gate PASS.
