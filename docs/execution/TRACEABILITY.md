# Tracciabilità requisiti → task → gate → test

Non duplicare lo stato: consultare TASKBOARD. Test ID qui sono pianificati, non file/test già esistenti. Quando implementati collegare percorso esatto e risultati a evidence; ogni requisito deve avere almeno un test o controllo esplicito, non solo codice.

| Requisito | Task | Gate di verifica | Test/controlli minimi |
|---|---|---|---|
| R-01 | T01,T04,T36 | G0,G6 | SC-01 scope review, nessuna feature deferred |
| R-02 | T03,T06,T17,T18,T26,T32,T35 | G0,G2,G6 | UI-01 responsive, UI-02 Android camera/permission/retry, UI-03 desktop |
| R-03 | T07,T08,T19,T20,T24,T26,T28,T30,T34 | G1,G3,G4,G6 | SEC-01 A/B read/write/job/blob, SEC-02 common catalog, SEC-03 private provenance, SEC-04 curator |
| R-04 | T09,T10,T13,T14,T17,T18,T25 | G2,G6 | REC-01 multipage/immutable, JOB-01 claim/lease/restart, JOB-02 retry/cancel, REC-02 manual |
| R-05 | T07,T19,T20,T24,T26 | G3 | CAT-01 chain/legal/store, CAT-02 GTIN/identity |
| R-06 | T21,T22,T25,T26 | G3 | AL-01 verified alias no resolver, AL-02 conflict/time scope, AL-03 A→B |
| R-07 | T07,T20,T21,T23,T24,T26,T27 | G3,G4 | CAT-03 taxonomy/cycles, HIST-01 400→380, HIST-02 explicit enrichment |
| R-08 | T13,T14,T15,T16,T17,T18,T33 | G2,G6 | REC-03 decimal reconciliation, REC-04 mixed tender, REC-05 discount/return/rounding, REC-06 revisions/stale/idempotence |
| R-09 | T16,T27,T28,T29 | G4 | PR-01 dimension/quantity, PR-02 promo, PR-03 idempotent source/withdrawal, PR-04 shared market/private source |
| R-10 | T30,T31,T32 | G5 | NUT-01 manual/optional, NUT-02 vision/null/qualifier, NUT-03 version and source isolation |
| R-11 | T02,T12,T14,T22,T23,T25,T31,T33 | G0,G2,G3,G5,G6 | AI-01 schema/fake failure, AI-02 routing counts, AI-03 ID allowlist/injection, AI-04 live eval A/B/C conditional |
| R-12 | T02,T03,T05,T08,T09,T10,T11,T18,T34,T35,T36 | G0,G1,G6 | OPS-01 clean build/CI, OPS-02 restore, OPS-03 private deploy/logs/secrets, OPS-04 regression |
| R-13 | T01,T04,T11,T36 | all | GOV-01 board vs evidence, GOV-02 handoff each subagent, GOV-03 resume test |
| R-14 | T04,T05,T06,T07,T09,T16,T24,T34,T36 | G0,G6 | ARCH-01 stable IDs/version/IO boundaries, ARCH-02 future lot linkage design review |

For each evidence record: test ID, task ID, commit, command, status, date, environment, sanitized artifact, reviewer. Explicit N/A only with reason, approval and alternative coverage. Gate failure is blocker, not green.

