# Handoff UI01/UI03/UI04 · Fondazioni

- **Timestamp UTC** 2026-12-01 18:43 UTC.
- **Sessione e assegnazione** coordinatore UI, pacchetto della ripresa Fase A. Owner W-A sul worktree delle fondazioni.
- **Destinazione** questo handoff, da integrare nel ramo `feature/ui-redesign` insieme al commit applicativo. Coordinatore avvisato in chat.
- **Ownership** CSS globale e shell, primitive condivise, asset font, configurazione PWA frontend e dichiarazione diretta Ionicons concordata. Lock rilasciato alla consegna.
- **Ruolo, modello e uso** subagente fondazioni. ID/effort effettivi e metriche non esposti. Nessuna escalation o delega.
- **Ramo e worktree** `feature/ui-redesign-wa` in `C:/source/repos/babbubba/bBasket-ui-a`. Base `e78db1f`, albero iniziale pulito. Commit applicativo `2bf2ee6`, seguito dal commit di questo handoff.
- **Task e gate** UI01, UI03 e UI04. Stato proposto REVIEW, UI-G1 da verificare.
- **Riferimenti** [checkpoint UI](../UI-HANDOFF.md), [handoff precedente W-A](UI01-04-wa.md), [piano redesign](../UI-UX-REDESIGN-1.0.md) §§ 2, 4, 6, 7, [design system](../DESIGN-SYSTEM.md), riferimenti dashboard [desktop](../mockups/desktop-dashboard.svg) e [mobile](../mockups/mobile-dashboard.svg).

## Scope e risultato

| Criterio | Stato | Evidenza |
|---|---|---|
| UI01 · Font, token, temi, focus e contrasto | PASS statico | Inter Variable 4.1 nell'asset pubblico con OFL, fallback di sistema e prefetch PWA. Token comuni e mapping Ionic primary/danger. Tema sistema/chiaro/scuro tramite il servizio esistente. Contrasti numerici sotto. |
| UI03 · Shell desktop/tablet/mobile, menu Account e login pubblico | REVIEW | Sidebar 240/72 px, drawer, bottom nav e pannello Altro; layout a un solo `ion-content`; dialog nativi; tema, Impostazioni ed Esci in Account; login senza navigazione privata. Sintassi template verificata. |
| UI03 · Route e grant | PASS statico per la shell | Menu filtrato per workspace, `CatalogCurator` e `AiConfigurationAdmin` distinti. Route e Session originali. Contratto `vista` concordato con UI05; attivazione acquisizione, rimozione nav/logout locali e ritorno contestuale in carico a UI05. |
| UI04 · Primitive e convenzioni | PASS statico | `PageHeader`, `EmptyState`, `StatusBadge`; button/field/badge/card/toolbar/table via CSS. API documentata in [UI-CONVENTIONS](../UI-CONVENTIONS.md). |
| UI-G1 · Esperienza reale, screenshot e accessibilità | NOT RUN | Build/typecheck completo, browser e stack isolato demandati al coordinatore per vincolo RAM. |

## Modifiche

- `app.html`, `app.ts`, `app.css` contengono shell, controllo dei link, stato attivo, dialog e layout responsive. Login e shell autenticata condividono l'unico router outlet. Il menu Account chiama direttamente il servizio Session e usa il percorso di uscita già in uso in Home.
- `styles.css` carica Inter, mappa Ionic, aggiorna focus, placeholder e disabilitati. `index.html` abilita `viewport-fit=cover` e richiede il resize del layout con tastiera sui browser che supportano `interactive-widget`.
- `public/fonts` contiene WOFF2 e licenza dal [rilascio Inter 4.1](https://github.com/rsms/inter/releases/tag/v4.1). `ngsw-config.json` aggiunge il font al gruppo pubblico. `package.json` e relativa voce root nel lockfile dichiarano Ionicons 8.1.1 già risolto da Ionic, senza ulteriori variazioni di dipendenze.
- `shared/ui` contiene i tre componenti standalone. Contratto per UI05 e consumo delle primitive in [UI-CONVENTIONS](../UI-CONVENTIONS.md). Nessun cambiamento a backend, API, parser, auth, route guard o feature.

## Test ed evidenze

| Comando o controllo | Ambiente | Exit code | Risultato |
|---|---|---:|---|
| `node --max-old-space-size=128 "$env:TEMP/bbasket-inter-b12fcdb180044638be434bc67e9db109/check-bbasket-ui.mjs"` dal worktree W-A | Windows, Node 26.13.0, pacchetti già presenti TypeScript 6.0.3 e Angular compiler 22.3.0 | 0 | Sintassi TS dei quattro sorgenti e parsing Angular dei quattro template. Verificati pin Ionicons/esportazioni, WOFF2 e SHA-256 `693b77d4f32ee9b8bfc995589b5fad5e99adf2832738661f5402f9978429a8e3`, OFL, riferimenti cache font. Contrasto calcolato dai token effettivi. |
| `git diff --cached --check` | Windows, worktree W-A | 0 | Diff applicativo. |
| `npm run lint`, `npm run typecheck`, `npm run build`, browser, screenshot, Docker e API | Vincolo risorse, attività X2 parallela | — | NOT RUN. Nessuno stack modificato e nessuna chiamata a Sparky. |

Minimi tra gli accoppiamenti verificati in **light / dark**, secondo luminanza relativa WCAG:

| Combinazione | Minimo light / dark |
|---|---:|
| Testo su superfici | 16,03 / 14,50 |
| Testo secondario, placeholder e disabilitati | 6,99 / 6,00 |
| Testo su CTA primary e hover | 5,18 / 7,92 |
| Testo azioni outline, anche hover | 4,52 / 6,27 |
| Testo e indicatore nav selezionata | 6,38 / 8,41 |
| Bordi controllo | 4,40 / 3,19 |
| Focus sui fondi verificati | 5,85 / 7,86 |
| Testo/focus su CTA danger Ionic | 6,47 / 9,45 |
| Badge success, warning, error, info (minimo) | 5,30 / 7,36 |

Il monogramma arancione è accompagnato dal wordmark ad alto contrasto. Il rapporto arancione/superficie chiara da solo è 2,80:1. L'indicatore di selezione usa il token dedicato.

## Blocchi e rischi

- Fino all'integrazione UI05, Home mostra ancora la navigazione locale. La shell genera `/?vista=acquisisci`, che UI05 deve collegare al componente di cattura esistente. Coordinatore avvisato.
- Lo smoke esistente cerca direttamente «Tema» e «Esci». Nel flusso autenticato deve aprire Account e riaprire il pannello al momento dell'uscita.
- Da verificare in browser dialog ed Escape con ritorno del focus, route/back, tastiera, larghezze 1440/900/390/360 px, assenza di overflow, CSS Ionic effettivo e aggiornamento cache asset in installazione PWA. Test fisico Android da coordinare col gate pertinente.

## Ripresa

Integrare `2bf2ee6` e questo handoff sul ramo UI, poi applicare in UI05 il contratto `vista` mantenendo `scontrino/job`. Eseguire i controlli npm in modo seriale quando c'è memoria disponibile e gli smoke sullo stack fake. Verificare in browser a 1440, 900 e 390 px con account base e grant amministrativi distinti. Diff controllato, nessun segreto, handoff persistito e coordinatore notificato. Board e checkpoint restano al coordinatore.
