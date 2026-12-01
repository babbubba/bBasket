# Convenzioni UI bBasket

[Design system](DESIGN-SYSTEM.md) · [Piano del redesign](UI-UX-REDESIGN-1.0.md)

## Layout e navigazione

- La shell ospita la navigazione e un solo `ion-content` per la pagina. La sidebar è persistente da 1024 px, il drawer copre la fascia da 768 a 1023 px, la barra mobile e il pannello Altro coprono il resto. La barra mobile occupa una riga del layout, con gli inset del dispositivo, per lasciare visibili i controlli in fondo alla pagina.
- Per Panoramica usare `/`, per l'elenco `/?vista=scontrini`, per Scansiona `/?vista=acquisisci`. La pagina iniziale gestisce le viste di elenco e acquisizione con il flusso esistente. `/?scontrino=…` e l'eventuale parametro `job` continuano ad aprire il dettaglio. In caso di entrambi i parametri, il dettaglio ha precedenza.
- Le pagine possono avere un ritorno contestuale alla lista o un breadcrumb interno. La navigazione globale, il tema e l'uscita sono nella shell. Impostazioni è nel pannello Account. Le voci workspace/grant seguono i dati della sessione e le route continuano ad applicare i propri guard.
- Su mobile la shell fornisce già gli inset orizzontali e la barra riserva spazio per l'inset inferiore. Eventuali azioni sticky nell'editor si posizionano rispetto allo scroll della pagina. Mantenere visibili focus, input e feedback con tastiera aperta. Per overlay di pagina usare un dialog accessibile con etichetta, focus iniziale, Escape e ritorno al controllo di apertura.

## Componenti standalone

Importare i componenti da `app/shared/ui/` usando il percorso relativo della feature.

| Classe e selettore | Contenuto |
|---|---|
| `PageHeader` · `bb-page-header` | `heading` obbligatorio per l'H1, `description` opzionale. Il contenitore con attributo `pageActions` ospita le azioni della pagina. |
| `EmptyState` · `bb-empty-state` | `heading` obbligatorio, `description` opzionale. `kind="loading"` annuncia uno stato, `kind="error"` un errore, `kind="empty"` mostra l'assenza di dati. Proiettare l'eventuale azione in `stateActions`. |
| `StatusBadge` · `bb-status-badge` | `label` obbligatoria. `tone` ammette `neutral`, `success`, `warning`, `error` e `info`. Usare testo che espliciti il significato dello stato. |

```html
<bb-page-header heading="Prezzi osservati">
  <div pageActions class="toolbar">
    <button class="btn btn-primary" type="button" (click)="search()">Cerca</button>
  </div>
</bb-page-header>
<bb-empty-state heading="Nessun prezzo trovato" description="Prova a cambiare il periodo." />
<bb-status-badge label="Confermato" tone="success" />
```

## Token e primitive CSS

- Usare i token `--color-*`, `--space-*`, `--radius-*` e `--control-height` in `styles.css`. Le superfici usano `--color-bg` per la pagina, `--color-surface` per i gruppi e `--color-surface-subtle` per aree secondarie. `--color-border` separa le superfici. `--color-control-border` identifica i controlli. `--color-brand` è riservato all'identità visiva. Per testo e azioni usare i token semantici, incluso `--color-on-action` su `--color-action`.
- `.btn` definisce un controllo nativo. Aggiungere `.btn-primary`, `.btn-secondary`, `.btn-tertiary` o `.btn-danger` secondo la gerarchia e usare `disabled` sui pulsanti. Durante il caricamento fornire un'etichetta testuale e conservare il focus fuori dagli elementi rimossi.
- `.field` racchiude etichetta, controllo e messaggio. Associare l'etichetta con `for` e riferire descrizioni o errori con `aria-describedby`. `.input` e `.select` danno la stessa resa a controlli in una toolbar.
- `.card` definisce un raggruppamento con un solo bordo, `.toolbar` dispone i controlli con ritorno a capo, `.table` usa il markup tabellare nativo. `.table-wrap` consente scroll orizzontale per tabelle complesse. Per le liste frequenti su smartphone privilegiare le card, mantenendo le stesse etichette e azioni. Applicare `.num` alle colonne di importi e quantità e formattare secondo locale, valuta e unità.
- Inter Variable 4.1 è servito da `public/fonts` con licenza OFL. Il preset di sistema rimane disponibile durante il caricamento o se il font fallisce. Icone della stessa famiglia Ionicons, con `aria-hidden="true"` quando il testo adiacente fornisce già l'informazione. Un pulsante con sola icona richiede un nome accessibile. [Distribuzione Inter](https://github.com/rsms/inter/releases/tag/v4.1)
