# Handoff c8b02f08 / GEO consolidamento / coordinator (interrotto: fine sessione)

- 2026-12-08, claude-sonnet-5-5; subagenti claude-opus-5-5 (sicurezza, integrità importi).
- Branch `integration/geo-safe` (da `origin/dev` `f4e4b8c`), PR https://github.com/babbubba/bBasket/pull/3 verso `dev`, **in bozza**. `feature/geo-rows-fix` intatto, non integrato.
- Stato proposto: REVIEW. **Manca il verdetto di integrità degli importi.**

## Fatto e verificato (su `829ec71`; commit successivi: CSS del titolo, commento, documenti)
- Merge di `fix/geo-g1g2-rollback` e del checkpoint; commit UI `f4e4b8c` conservato. Raffinatore, tile, regole spaziali identici alla baseline prima di GEO.
- Restore NuGet con audit, build `-warnaserror`, 1308/1308 con PostgreSQL, frontend lint/typecheck/api:check/build, npm audit high, gitleaks, nessuna modifica di modello pendente, migrazioni solo additive.
- Smoke Compose isolato PASS; smoke UI 140/140 dopo la correzione `5b486b7` (prima 136/140).
- Sicurezza G4c: APPROVE WITH RESIDUALS ([report](../reviews/20261208-GEO-G4c-security-reverification.md)).
- Backup fresco della demo (`~/.local/share/bbasket/backups/bbasket_dev-20261208-geo-gate`), restore drill isolato PASS (80 tabelle, 98 blob, chiavi provider decifrabili), aggiornamento 28→30 con dati economici invariati e ritorno alle immagini precedenti PASS. Demo riavviata per circa 10 s, non ridistribuita.
- Copia cifrata pronta in `~/.local/share/bbasket/offhost/` (passphrase nel file omonimo), **non ancora copiata fuori da bStation**.

## Non completato
- Review di integrità: in corso alla chiusura. Salvate solo le sonde parziali in `docs/reviews/20261208-GEO-integrity-probes/` (non rieseguite, nessun risultato). Se non esistono `docs/reviews/20261208-GEO-consolidated-amount-integrity.md` e il relativo handoff, rifarla.
- Esito della CI della PR: in corso alla chiusura.

## Residui noti
- N1: `ResolvePinnedAsync` ripiega sul derivato anche per errori transitori di database (riletture pagate perse, nessun importo falso). N2: rilevatore di righe sincrono, fino a ~3 s in Debug. N3, N4 informativi.
- Difetti preesistenti nella baseline segnalati dalla review G1/G2 (S1 a 2,5–3°, S3): da confermare con la review di integrità.

## Ripresa
1. `gh pr checks 3`.
2. Completare la review di integrità; solo dopo togliere la bozza e chiedere l'approvazione.
3. Seguire [GEO-NEXT-PLAN](../execution/GEO-NEXT-PLAN.md). Nessun merge, deploy o chiamata AI senza autorizzazione.
- Pulizia da fare: worktree `review-sec-g4c`, `review-int-candidate`, `review-int-baseline`, container `bbasket-intrev-pg-20261208`.
