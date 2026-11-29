# ADR register — baseline 3.2 — reviewed candidate

Statuses: Accepted design direction (not implementation evidence), Proposed M0 validation, Superseded, Rejected. Change via dated ADR with context/options/tradeoffs/decision/consequences/tests/approver. No silent override.
| ADR | Status | Decision / alternatives and rationale |
|---|---|---|
| ADR-01 | Accepted direction | Angular+Ionic+Capacitor vs Flutter/React Native/Angular Bootstrap: reuse expertise and web/mobile UI; test real camera/HTTPS; native desktop not required |
| ADR-02 | Accepted direction | .NET 10 modular monolith + EF/Postgres vs microservices; fewer moving parts, modules separable |
| ADR-03 | Accepted direction | shared catalog/pricing global from first migration; personal workspace isolation; no catalog clone; tenant tests mandatory |
| ADR-04 | Accepted direction | single harness four specialists + deterministic orchestrator vs generalist or autonomous multi-agent; measure A/B, optional C |
| ADR-05 | Proposed | lightweight OpenAI-compatible adapter default; MAF optional spike, tool calling/repair only proven |
| ADR-06 | Accepted direction | original files immutable, filesystem behind object storage abstraction vs DB blobs/S3 now; consistency and restore tested |
| ADR-07 | Proposed | PostgreSQL job queue lease/fencing, one GPU active, bounded retry; no external broker |
| ADR-08 | Accepted direction | human confirm acquisition; curator separate global approvals; no automatic AI writes |
| ADR-09 | Accepted direction C-02 | independent draft and published immutable revision pointer, stable line identity with lineage, immutable format snapshots, audited revisions; no silent historical recalculation |
| ADR-10 | Accepted direction C-01; mechanism M0 | real private authentication and server-side actor/workspace mapping, distinct curator; pre-provisioned accounts, standard ASP.NET auth, no signup. Validate concrete cookie/native bearer/proxy trust at G0a/G0b |
| ADR-11 | Accepted direction C-04; policy details M0 | authorization for all contribution types, private evidence, global approved knowledge; pending→approved/re-evaluated/withdrawn lifecycle, no auto change of historical records; public privacy/aggregation deferred |
| ADR-12 | Accepted direction C-03; details M0 | canonical economic component ledger, raw evidence separate, counted/included/unknown, decimal strings, positive qty returns negative amount, explicit rounding/tolerance, unknown store personal-only |
| ADR-13 | Proposed | model/capability, image/job budgets, dataset/metrics targets, package versions from M0 |
| ADR-14 | Accepted direction | scope Slice 01 only; web/PWA desktop; no inventory or store publishing |

User approval 2026-11-29: C-01, C-02, C-03, C-04 design directions explicitly approved. Implementation details and additional 3.2 clarifications remain proposed where M0 proof/decision needed; no gate has passed. M0 must record verified versions, hardware/network authorization, benchmark thresholds, schema/API decisions and actual spike evidence. Open question log with owner, deadline/gate, alternatives, recommendation; no fake approvals. Source references for agent verification: https://angular.dev/ ; https://ionicframework.com/docs/angular/overview ; https://capacitorjs.com/docs ; https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core ; https://www.postgresql.org/docs/current/pgtrgm.html ; https://github.com/ggml-org/llama.cpp ; https://learn.microsoft.com/en-us/ef/core/querying/filters . These are documentation entry points, not proof of installed compatibility.

ADR-15 (proposed, passata 3): split G0a/G0b; explicit fake/manual exception; G4/G5 parallel after G3. ADR-16 (proposed): typed price bases and attribution/derivation snapshot, multi-basis nutrition, all global DTO allowlists. ADR-17 (proposed): feature-level contract freeze/additive migrations, minimal single worker, no extra infrastructure. ADR-18 (proposed): future cloud readiness checklist in scope, no implementation now.

ADR-19 (proposed M0, passata 4): discriminating verified alias reuses verified format even when not printed; source VerifiedAlias; private confirmed pending reuse; review conflict, no AI auto-approval. ADR-20 (proposed M0): deterministic authorized price publication for ordinary eligible observations, one source per observation, pending/backfill/revoke lifecycle; curator reviews anomalies. ADR-21 (proposed M0): curator global grant with sanitized contribution DTO only, no implicit tenant impersonation; revocation/void fencing. ADR-22 (proposed M0): test domain Italy/EUR, generic schema preserves currency, no FX. No new public cloud features. See [final report](../reviews/PASS-04-FINAL.md) for review status. M0 records owner, source/version, decision/approval and evidence; candidate is not approval.
