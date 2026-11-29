# Tracciabilità requisiti → task → gate → test

Generata dai mapping dei 36 task per milestone; stato solo in TASKBOARD. Test ID pianificati, non file già implementati. Aggiornare in modo bidirezionale quando cambia backlog, verificare assenza duplicate/dangling/cycle. Evidenze reali in docs/evidence.

| Requisito | Task | Gate di verifica | Test/controlli minimi |
|---|---|---|---|
| R-01 | T01,T04,T36 | G0a,G6 | SC-01 scope review, nessuna feature deferred |
| R-02 | T03,T06,T17,T18,T26,T32,T35 | G1,G2,G6 | UI-01 PWA responsive e installabile, UI-02 camera/file/retry PWA e Android nativo in G6, UI-03 desktop; UI-04 authenticated camera/upload TLS and origin; UI-05 light/dark and installable APK |
| R-03 | T03,T04,T07,T08,T12,T16,T19,T20,T21,T24,T26,T28,T30,T34 | G1,G3,G4,G6 | SEC-01 A/B read/write/job/blob, SEC-02 common catalog, SEC-03 private provenance, SEC-04 curator; SEC-05 real HTTP identities, forged headers, contribution authorization/revocation; SEC-06 curator sanitized projection, session/cache/CSRF and revoke race; SEC-07 AI admin grant and non-admin denied |
| R-04 | T09,T10,T13,T14,T17,T18,T25 | G2,G6 | REC-01 multipage/immutable, JOB-01 Quartz persistent recovery, missing trigger after commit, generation fence, JOB-02 retry/cancel, REC-02 manual; REC-07 duplicate decision, REC-08 long receipt coverage/manual no-photo; REC-12 common semantic schema across layouts/raw abbreviations/multi-fragment grouping |
| R-05 | T07,T19,T20,T24,T26 | G3 | CAT-01 chain/legal/store, CAT-02 GTIN/identity; CAT-04 scoped retailer code and product-format FK |
| R-06 | T21,T22,T24,T25,T26 | G3 | AL-01 verified alias no resolver, AL-02 conflict/time scope, AL-03 A→B; AL-04 discriminating alias and private pending reuse; AL-05 enriched verified format reused without printed weight and no LLM; AL-06 ambiguous abbreviated text/cross-retailer scope |
| R-07 | T07,T20,T21,T23,T24,T25,T26,T27 | G3,G4 | CAT-03 taxonomy/cycles, HIST-01 400→380, HIST-02 explicit enrichment; HIST-03 line lineage and no automatic historical overwrite |
| R-08 | T13,T14,T15,T16,T17,T18,T33 | G2,G6 | REC-03 decimal reconciliation, REC-04 mixed tender, REC-05 discount/return/rounding, REC-06 revisions/stale/idempotence; REC-09 canonical ledger discount once, unknown inclusion; REC-10 published visible during reprocess; REC-11 void/cancel late results, exact vs discrepancy and manual no-photo |
| R-09 | T07,T16,T24,T27,T28,T29,T34 | G4 | PR-01 dimension/quantity, PR-02 promo, PR-03 idempotent source/withdrawal, PR-04 shared market/private source; PR-05 pending→published→withdrawn, PR-06 typed numerator/denominator and spending summary; PR-07 backfill/revoke race and policy-version publication; PR-08 general opt-in automatic publish/revoke |
| R-10 | T07,T30,T31,T32 | G5 | NUT-01 manual/optional, NUT-02 vision/null/qualifier, NUT-03 version and source isolation; NUT-04 multi-basis and private source revocation; NUT-05 manual no job and B read approved profile only |
| R-11 | T02,T04,T12,T14,T18,T22,T23,T25,T26,T31,T33 | G0a/G0b,G2,G3,G5,G6 | AI-01 schema/fake failure, AI-02 routing counts, AI-03 ID allowlist/injection, AI-04 live specialist smoke; comparative A/B/C optional; AI-05 small pilot, coverage and per-stage smoke; AI-06 per-specialist model selection, capability check, pinned version |
| R-12 | T02,T03,T04,T05,T08,T09,T10,T11,T12,T18,T24,T34,T35,T36 | G0a/G0b,G1,G6 | OPS-01 clean build/CI, OPS-02 restore, OPS-03 private deploy/logs/secrets, OPS-04 regression; OPS-05 retention and private authentication/restore; OPS-06 local Docker and original retention |
| R-13 | T01,T04,T11,T36 | all | GOV-01 board vs evidence, GOV-02 handoff each subagent, GOV-03 resume test; GOV-04 active lock and subagent handoff transfer; GOV-05 milestone autonomy and main/dev/feature |
| R-14 | T01,T04,T05,T06,T07,T09,T16,T24,T34,T36 | G0a/G0b,G6 | ARCH-01 stable IDs/version/IO boundaries, ARCH-02 future lot linkage design review; ARCH-03 additive migrations and stable revision lineage |

Evidence record: test ID, task ID, commit, command, status PASS/FAIL/NOT RUN, date, environment, sanitized artifact, reviewer. N/A only nonmandatory, reason/approval/alternative coverage; no waiver security/integrity/Must/live gates. Gate failure is blocker.
