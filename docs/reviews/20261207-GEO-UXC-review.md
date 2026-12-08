# Review UX, accessibilità e parità — GEO-UXC (`feature/geo-review-ux`)

- Data: 2026-12-07
- Revisore: subagente indipendente in sola lettura (claude-fable-5-2, effort high); testo riassunto dal coordinatore
- Ambito: `bcaa78d..99c79b3` (U1, UXC-1…9, interruttore normalizzata/originale)
- Comandi: lint, typecheck e build exit 0
- Verifiche a runtime: Chromium headless con fixture sintetiche, senza dati reali, demo o backend

## Verdetto

**Non pronto per il merge** finché non sono corretti B1 e B2. S1–S9 vanno corretti prima del deploy.

## Bloccanti

| ID | Problema | Correzione |
|---|---|---|
| **B1** | Su smartphone la barra della pagina deborda quando esiste una revisione pubblicata (larghezza da 375 fino a 768 px). «Altro» e «Foto» escono dallo schermo e diventano irraggiungibili, perché `ion-content` ha `overflow-x: hidden`; il titolo collassa a larghezza 0. Si perdono così le azioni del ciclo di vita su ogni scontrino confermato. | Indietro e «Foto» solo icona sotto 48rem, schede di versione restringibili o su seconda riga, `h1` flessibile. Casi del banco di prova con `published` a 360/375/390/412/768 px, misurando lo `scrollWidth` della barra. |
| **B2** | L'output `select` di `receipt-lines` collide con l'evento DOM nativo `select`, che risale. Selezionando del testo in una cella la selezione della riga diventa l'oggetto `Event`; su smartphone il bottom sheet si chiude. | Rinominare gli output (`lineSelect` e simili, anche `toggle` e il `select` dell'evidenza), controllare il tipo in `chooseLine`, attivare `no-output-native`. |

## Da correggere

| ID | Problema | Correzione |
|---|---|---|
| S1 | Alt+↓/↑ agisce in ogni sezione e dentro i controlli nativi (date, select). | Solo nella scheda Articoli e fuori da select e date. |
| S2 | Il popover di conferma non riceve il focus quando il primo controllo è disabilitato. | Selettore `:is(input, textarea, button):not(:disabled)` oppure focus sul titolo. |
| S3 | Gli errori non sono percepibili con un overlay aperto (bottom sheet della riga, popover di conferma). | Mostrare il feedback dentro sheet e popover. |
| S4 | Su smartphone mancano badge di stato, nome accessibile del flag di lettura e stato testuale della quadratura. | Badge compatto, `aria-label` sul flag, stato testuale della quadratura. |
| S5 | Dialog delle azioni e sheet della riga si aprono prima che il contenuto sia renderizzato, quindi il focus non va sul titolo. | `showModal` e focus dentro `afterNextRender`. |
| S6 | Un collegamento con `lineIdentityId` assente dalla bozza produce un chip «riga null» e una selezione inesistente. | Filtrare questi collegamenti; ignorare le chiavi sconosciute. |
| S7 | La chiusura automatica della sidebar non si riapplica dopo un'apertura manuale. | Reimpostare all'ingresso in revisione. |
| S8 | Focus sui segni dell'immagine poco visibile: in tema scuro, sui segni accesi, assente sui quadrilateri. | Anello scuro fisso con alone bianco. |
| S9 | Su smartphone la barra della foto deborda quando esiste l'immagine normalizzata: «Riquadri» e legenda irraggiungibili. | `flex-wrap` o etichette brevi. |

## Minori (selezione)

| # | Problema |
|---|---|
| 1 | Ctrl+S blocca l'azione predefinita del browser anche senza nulla da salvare. |
| 3 | Alt+Shift+↓ lascia aperti tutti i dettagli visitati. |
| 5 | Esc chiude il dialog delle azioni durante un'operazione in corso. |
| 6 | Stato del popover non aggiornato dopo la conferma. |
| 7 | Splitter: contrasto della maniglia, gestione di `lostpointercapture`, scrittura su ogni `pointermove`. |
| 8 | `.notice-close` sotto i 24 px. |
| 11 | Live region troppo loquaci. |
| 12 | «Tasti» nascosto quando l'editor è stretto. |
| 13 | `aria-haspopup` mancante su «Altro». |
| 16 | Stringa del badge confrontata letteralmente invece di usare `row.ai`. |
| 17 | Focus su un segno stimato senza l'etichetta «posizione stimata». |
| 18 | ▲/▼ spostano il focus nella riga. |
| 20 | Immagine normalizzata non decodificabile senza fallback. |
| 21 | Etichette dell'interruttore e del dialog foto. |

## Verificato OK

- **Parità funzionale:** tutte le azioni precedenti esistono con le stesse guardie dirty/needsReload/busy.
- **Pulizia delle risorse:**
  - nessun loop di signal ed effect;
  - listener e object URL rilasciati;
  - scorciatoie isolate dalle altre pagine;
  - localStorage protetto.
- **Riquadri stimati e precisi:** uno stimato non è mai mostrato come preciso, in nessuna delle due viste.
- **Contratto C:**
  - vista predefinita normalizzata;
  - `normalizedBox` usato solo con la versione coerente;
  - altrimenti proiezione a quadrilatero;
  - fallback in caso di matrice non valida, versione sconosciuta o 404;
  - preferenza conservata.
- **Accessibilità:** nomi di celle e input, `aria-current`, splitter, testo dello stato.
- **Sicurezza:** nessun `innerHTML` con dati, nessuna risorsa esterna.
