# Stack UI isolato (AI fake) - BOZZA NON TESTATA

Stato: solo `Start-UiStack.ps1`, `Stop-UiStack.ps1`, `compose.ui.yaml` scritti, mai eseguiti.
Mancano `seed-ui-data.mjs` e `capture-ui-shots.mjs`.

Avvio (crea il tag `bbasket-ui-api:base` da `ghcr.io/babbubba/bbasket-api:0.1.0-beta.1-local`, originale intatto):

    pwsh tests/smoke/ui/Start-UiStack.ps1 -FrontendPath <worktree-root> -Port 58713

Ricostruire la web image per un worktree: stesso comando con `-FrontendPath <worktree> -RebuildWeb`.
Stop (solo progetto UI): `pwsh tests/smoke/ui/Stop-UiStack.ps1 [-RemoveVolumes]`.
Dati privati: `%LOCALAPPDATA%\bBasket\private\ui-redesign\stack\` (stack.json, secrets/).
Account A = curatore + admin AI (capabilities nel JSON di provisioning), B = utente semplice.
Da verificare: l'immagine API base deve includere le migrazioni T26-T32 (il worktree arriva a T31).
