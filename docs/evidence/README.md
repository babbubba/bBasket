# Evidence index

Contiene prove ripetibili sanitizzate, non dati reali. Nominare YYYYMMDD-Txx-test-or-gate.md, link dal taskboard/handoff; test logs grandi fuori Git o artifact CI autorizzato. Ogni report: timestamp, commit, environment/package/model versions, test IDs, command, exit code, expected/actual, pass/fail/not run, sample counts, artifact location/hash, reviewer, blocker. Nessuna dichiarazione verde senza prova. Non includere originali scontrini/etichette, raw AI payload, IP privati, credenziali, identità personali, path sensibili. Dataset reale in storage locale autorizzato; manifest sintetico o redatto. CI usa fixture sintetiche e fake provider.
Gate evidence G0a/G0b…G6: collegare tutti task e test pertinenti, decisioni ADR, approvazione se richiesta. Report eval specialisti (A/B/C solo se eseguito) registra holdout, catalog snapshot, prompt/schema/model settings, cold/warm, metrics, errors and limitations. Report Android registra device/OS/build/network (senza indirizzi privati), camera/permission/retry. Restore report verifica DB/blob consistency e checksum. Report di revisione documentale in docs/reviews (non prova runtime). Nessuna evidenza runtime presente nella baseline 3.4. Test mirati, small pilot e smoke reali; A/B/C comparativi facoltativi. Rapporto passata 4 è controllo documentale, non gate evidence. Gate live richiede prove effettive, NOT RUN non PASS. A/B HTTP auth real test identity (no secrets), evidence ledger and lifecycle revision/source, typed basis and multi-basis nutrition.


- [Inventario Windows T01](T01-inventory.md) e [verifica bootstrap](../handoffs/20261129-1724Z-M0A-T01-coordinator.md).
- [T02 — vision](T02-vision.md) e [T03 — Android](T03-android.md).
- [Contratti T04](T04-M0-contracts.md) e [decisione G0a/G0b](../handoffs/20261129-1743Z-M0-coordinator.md).
- [T34 — sicurezza e restore effettivo](20261201-T34-security-restore.md) e [runbook operativo](../runbooks/operations.md).
- [T33 — pilota specialisti AI su stack privato reale](20261201-T33-specialists.md) e [handoff](../handoffs/20261201-T33-specialists.md).
