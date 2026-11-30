# Handoff T18-R2 / coordinatore

- Sessione M2-LIVE-R2, 30 novembre 2026, chiusura 21:56 UTC. Branch `codex/t18-live`, worktree `bBasket-t18`. Base ereditata `8efedbc`, checkpoint iniziale `f2b1633`.
- Mandato R2 eseguito. T18 e G2 BLOCKED, G0a, G0b e G1 PASS. Lock rilasciati.
- Subagenti: `t18_verify` (Sol/low) per Sparky, `t18_wire` (Sol/medium) per primitive e contratto isolati. Metriche di sessione non disponibili. Board, requisiti G2, smoke PWA e integrazione a carico del coordinatore.
- Fonti: [T18](../execution/tasks/M2.md#t18), [gate](../spec/08-quality-release.md), [harness](../spec/05-ai-harness.md), [handoff precedente](20261130-2007Z-T18-codex-coordinator.md).

## Scope e risultato

1. Verificato worktree e conservato il diff T18 precedente in Git dopo controllo whitespace e scansione Gitleaks redatta. L'HEAD di `dev` è `513d186`; il worktree di `main` conserva le modifiche locali preesistenti.
2. La directory dataset indicata è assente. I sei WEBP allegati sono accessibili fuori repo. Foto, sidecar, trascrizioni e output raw rimangono privati.
3. Discovery preliminare riporta LFM, Qwen e varianti Inkling. Un controllo LFM strict nativo risponde correttamente a un contratto breve; quattro risposte negative vengono respinte dal validatore locale. Il provider ha rifiutato il WEBP diretto; si usa una derivata JPEG per il probe, preservando l'originale.
4. Lo smoke PWA assegna al file il MIME corrispondente all'estensione (JPEG, PNG o WebP) e abilita l'emulazione mobile con `BBASKET_SMOKE_MOBILE=true`. `node --check` e `git diff --check` exit 0.
5. `tests/smoke/Invoke-ComposeSmoke.ps1 -Port 58462` con tag unici temporanei, exit 0. HTTPS, Identity/CSRF, isolamento A/B, checksum originale dopo restart API, accodamento Quartz e revisione fake verificati con fixture sintetiche. Stack e volumi rimossi. Questo esito copre lo smoke fake HTTP.
6. Sei prove raw LFM, con omissioni economiche nei campioni lunghi. Sul caso corto, interpretazione LFM e fallback Qwen senza immagine hanno prodotto JSON valido con errori di contenuto. Inkling Mini ha superato la prova vision sintetica e ha raggiunto il limite in entrambi i preflight strict. Qwen ha restituito box misurabili sul JPEG annotato e ha recuperato un totale mancante su ritaglio mirato. [Evidenza R2](../evidence/20261130-T18-r2-pipeline.md)
7. Primitive sperimentali e 17 regressioni sintetiche in `tests/bBasket.Api.Tests/Experiments/`. Nessun cambio al percorso applicativo. `dotnet restore <progetto test> --locked-mode --source https://api.nuget.org/v3/index.json` e `dotnet test <progetto test> --no-restore` da directory esterna con SDK 10.0.403/VSTest e PostgreSQL 18.7 isolato, exit 0. 85 passati, 0 falliti, 0 ignorati. DB temporaneo rimosso (exit 0).
8. `git ls-remote --heads origin main dev codex/t18-live`, exit 0: remoto dev `513d186`, main `78b055a`, T18 `8efedbc`. `gh run list --branch dev --limit 1`, exit 0: CI verde su `513d186`. Nessun aggiornamento remoto in questa sessione.

## Consegne e blocco

- [Handoff prove Sparky](20261130-T18-r2-sparky.md) e [handoff disegno](20261130-T18-r2-design.md) verificati. Tutti gli artefatti reali sono rimasti fuori repository. Configurazione e servizi globali di Sparky invariati.
- Nessun candidato semantico ha superato la verifica di riscontro nel testo. Smoke PWA live R2, conferma, ledger, revisione e duplicato non eseguiti. Le prove fake, i controlli al provider e lo smoke applicativo one-shot precedente restano distinguibili. Integrazione su `dev` e M3 subordinate a G2.

## Ripresa

Provare sul caso corto un wire semantico che seleziona ID e token o intervalli esatti del transcript per ruolo. Lasciare la lettura delle stringhe e la normalizzazione al backend. Convalidare copertura economica, tender/resto, riferimenti e associazione articolo-importo prima di ripetere su un secondo layout. Promuovere le primitive nell'harness solo a prova superata, con checkpoint privato versionato, budget e fence esistenti. Avviare smoke PWA reale fino a ledger, revisione riletta, duplicato, retry e idempotenza. T19/T20 dopo G2.
