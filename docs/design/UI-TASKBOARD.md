# UI taskboard — indipendente dal parser

Owner unico coordinatore UI. Chiusura controllata del 1 dicembre 2026. `dev` contiene il sottoinsieme verificato fino a `39af6bc` tramite `1d8bdc8`. L'editor e la modifica della navigazione PWA restano sul ramo UI. [Evidenze e ripresa](UI-HANDOFF.md).

| ID | Stato | Note |
|---|---|---|
| UI01 | REVIEW | `2bf2ee6`, Inter 4.1 + OFL, contrasti numerici, lint/typecheck exit 0. Resa in browser da verificare. |
| UI02 | REVIEW | `9a64277`, tavola light/dark e controlli statici SVG/PNG/ICO, PNG 512 ispezionata. Resa delle taglie piccole da verificare. |
| UI03 | REVIEW | `2bf2ee6`, shell desktop/tablet/mobile, Account e tema, lint/typecheck exit 0. Flussi browser dopo UI05. |
| UI04 | REVIEW | `2bf2ee6`, componenti `shared/ui` e `UI-CONVENTIONS.md`, lint/typecheck exit 0. Adozione e verifica visiva in corso. |
| UI05 | REVIEW | `680eba9`, Panoramica, scontrini e acquisizione. Sintassi Angular/TS e diff verificati, browser in attesa. |
| UI06 | REVIEW | `8a57953`, `e842664`, presentazione, schede, quadratura e foto mobile. Integrazione con X2 e smoke pendenti. |
| UI07 | REVIEW | `ea60180`, spesa, storico e mercato. Verifiche statiche Angular/TS/CSS, browser in attesa. |
| UI08 | REVIEW | `b396bf7`, `3998ffc`, catalogo, proposte, nutrizione, curatela, admin AI, login e impostazioni. Controlli statici passati. |
| UI09 | REVIEW | `0e1a319`, manifest/cache/sorgenti Android verificati staticamente. Installazione PWA e launcher pendenti. |
| UI10 | REVIEW | Smoke aggiornato e sintassi verificata. Browser, screenshot e regressioni dei flussi pendenti per memoria. |
| UI-STACK | REVIEW | Start e Stop exit 0 con bundle precompilato, HTTPS e due account verificati. Seed e catture pendenti per memoria. |
| UI-G1 | PENDING | Accettazione umana; non altera G0–G6 |

Integrare l'editor dopo riconciliazione presentazionale con X2 e smoke sul risultato. Il completamento dei task richiede le evidenze applicabili.
