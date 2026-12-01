# Ultimo checkpoint — M4/M5 integrati, G4/G5 in verifica

Subentro Claude dopo l'interruzione Codex. Tutto il codice M4/M5 è su `dev` e pubblicato: T28 (merge `0b16eef`, catena migrazioni T30→T28→T31, duplicato `T28MarketCombined` scartato), T29 (`a97d928`), T31 (`565691a`), T32 foto (`8f0811b`), fix pesi ℮ (`833b038`). Suite backend 329/329; frontend typecheck/lint/build/api:check OK; upgrade DB verificati da nuovo, da T30, da T28 e fuori ordine (T31 prima di T28). Handoff: [T28](20261201-T28-recovery.md), [T29](20261201-T29-recovery.md), [T31](20261201-T31-recovery.md), [T32 foto](20261201-T32-photo.md).

Smoke live G5 (stack isolato, Qwen 3.5 su Sparky, kit e foto privati fuori Git): 4 etichette/6 foto, tonno 3 foto in un'unica acquisizione e una chiamata; valori 35/35 con base corretta (100 g, 100 g sgocciolato per olive e mais) ed evidenza per pagina; UI desktop chiaro e 375 px scuro senza overflow. Pesi netti stampati con ℮ scartati dal mapper → fix `833b038`, rerun in corso. Peso sgocciolato tonno 112 g corretto.

**Stato:** T29/T31/T32 REVIEW (integrati, verifica live in corso). G4 e G5 PENDING, non PASS. Prossimo: rerun smoke pesi, prova privacy immagini/approvazione e lettura B (G5), smoke UI prezzi/mercato 375 px (G4), poi M6. Android: `adb devices -l` senza dispositivi al preflight Codex. Strategia Git vincolante aggiornata in [WORKFLOW](../execution/WORKFLOW.md#integrazione-e-pulizia-git-vincolante-2026-12-01). `receipt-result.json` non tracciato nel worktree `dev` contiene una trascrizione reale: mai committarlo.

## Evidenza M3

M3 completato su `dev`: catalogo e tassonomia (T20), alias e retrieval (T21), resolver (T22), classificatore (T23), proposte, curatela, relink, merge e idempotenza (T24), orchestrazione specialisti (T25), UI catalogo, curatela, proposte e admin AI (T26), più il follow-up T18 X1 (anomalie consultabili, budget per segmento). G3 PASS con test A→B automatico e smoke live su Sparky (R1, R3, admin, UI 375 px chiaro/scuro). [Handoff coordinatore](20261201-M3-coordinator.md) · [Evidenza live](../evidence/20261201-G3-live-smoke.md) · [A→B](../evidence/20261201-G3-acceptance.md)

## Storico

T18 DONE e G2 PASS sul ramo `codex/t18-live`: trascrizione LFM con layout nativo, interpretazione Qwen per riferimenti, ricostruzione e validazione deterministiche in .NET. [Evidenza](../evidence/20261201-T18-live-two-stage.md) · [Handoff](20261201-T18-live-coordinator.md)
