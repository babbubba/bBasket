# Handoff W-C - stack UI isolato (PARZIALE)

Branch: feature/ui-redesign-wc. Commit: vedi `git log -1` (test(ui): isolated fake-AI stack and screenshot tooling, parziale).

## Fatto
- `tests/smoke/ui/Start-UiStack.ps1`, `Stop-UiStack.ps1`, `compose.ui.yaml`, `README.md` scritti.
- Scelte: project `bbasket-ui-<8hex>` generato al primo avvio; porta default 58713 (lo script verifica che sia libera); subnet 172.30.87.0/24, proxy 172.30.87.10 (lo script verifica collisioni); immagini `bbasket-ui-api:base` (alias `docker tag` di `ghcr.io/babbubba/bbasket-api:0.1.0-beta.1-local`) e `bbasket-ui-web:<tag>`.
- Capability: `--provision-account` accetta `capabilities: ["CatalogCurator","AiConfigurationAdmin"]` nel JSON (AccountProvisioning.cs); nessuna modifica backend. Un account senza workspace richiede almeno una capability.
- Fake AI: `Ai__Mode=Fake` via `tests/smoke/compose.fake.yaml`; la bozza fake ha warning `IncompleteCoverage` (vedi compose-http.mjs). Altro non analizzato.

## NON fatto / non testato
- Gli script NON sono mai stati eseguiti (nessun exit code da riportare).
- `seed-ui-data.mjs` e `capture-ui-shots.mjs` non scritti; nessuno screenshot baseline.
- Non verificato che l'immagine API base contenga le route T26-T32 (worktree arriva fino alla migrazione T31).

## Risorse Docker create
Nessuna: nessun container, immagine, rete, volume, tag o progetto compose creato; nessuna directory privata creata. Nessun processo in corso.
