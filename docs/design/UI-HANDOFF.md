# UI handoff — ripresa del redesign

Checkpoint 1 dicembre 2026, ore 19:50 (Europe/Rome). [Stato dei task](UI-TASKBOARD.md). UI-G1 attende evidenze e accettazione visiva del committente.

## Branch e integrazioni

- `feature/ui-redesign` in `C:/source/repos/babbubba/bBasket-ui`, remoto iniziale `e78db1f`, base funzionale `02ac785`. Integrati `2bf2ee6` e `10cb48e` (Inter OFL, shell responsive, account/tema, componenti e [convenzioni](UI-CONVENTIONS.md)), `c94c4f4` e `a944711` (stack sintetico, seed e catture).
- Worker `feature/ui-redesign-wa` nel worktree `bBasket-ui-a` per UI05. Worker `feature/ui-redesign-wb` nel worktree `bBasket-ui-b` per UI02. Tooling da `feature/ui-redesign-wc` in `bBasket-ui-c` con handoff integrato.
- Sol 6.2 medium per fondazioni, UI05 e tooling. Luna 6 low per asset. Massimo due worker attivi nel checkpoint. Token, crediti e hit cache non esposti.

## Evidenze e prossimi passi

- `npm run api:check` sul ramo UI a `e78db1f`, exit 0. `npm run typecheck` e `npm run lint` sul codice fondamenta `2bf2ee6`, exit 0. `git diff --check` sui contributi, exit 0.
- Parsing PowerShell (3 file), `node --check` (4 file), `docker compose config` con valori sintetici e controllo di binding, fake e isolamento, exit 0. [Handoff stack](handoffs/UI-stack-ripresa.md). L'avvio e il seed attendono esecuzione. Chrome di sistema e Playwright disponibili. La cattura copre 1440×900, 1920×1080, 768×1024, 390×844 e 375×812 in chiaro e scuro.
- Circa 600 MiB di RAM libera al checkpoint, 31,3 GiB totali. Build, avvio di nuovi container e browser differiti per non interferire con le sessioni attive. Quando torna margine, eseguire le operazioni pesanti una alla volta nel worktree UI seguendo [le istruzioni dello stack](../../tests/smoke/ui/README.md).
- UI05 implementa `/`, `/?vista=scontrini` e `/?vista=acquisisci`; preserva `/?scontrino=…` e `job`. Restano UI07, UI08, UI06 presentazionale, UI09, UI10, adeguamento minimo del browser smoke al menu Account e verifica effettiva di tutti i flussi.
- Il progetto contiene lo spike Capacitor e i sorgenti delle icone adattive. Una pipeline Android completa e la verifica su dispositivo restano pendenti.

## Isolamento dal parser

Il confronto `02ac785..dev` individua sovrapposizioni in `receipt-detail.{ts,html}`, `receipt-evidence.{ts,html}`, `receipts.css`, OpenAPI e tipi generati. Rinviare l'editor dopo le altre schermate e limitare il diff alla presentazione. Lasciare la riconciliazione dei rami a una futura integrazione autorizzata. La sessione UI usa solo worktree UI, tag/reti/volumi propri e AI fake. Nessuna risorsa X2 o `bbasket-personal` modificata.
