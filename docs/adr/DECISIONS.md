# ADR register — baseline 3.0-draft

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
| ADR-09 | Accepted direction | immutable format snapshots and audited revisions; no silent historical recalculation |
| ADR-10 | Proposed | private experiment access via trusted identity/config, explicit curator policy; no public auth implementation |
| ADR-11 | Proposed | price contribution opt-in/config for private experiment; separate source, public aggregation/privacy deferred |
| ADR-12 | Proposed | decimal precision/lexical JSON, EUR tolerance, positive quantity returns with negative amount, unknown store personal-only, current taxonomy filters + audit |
| ADR-13 | Proposed | model/capability, image/job budgets, dataset/metrics targets, package versions from M0 |
| ADR-14 | Accepted direction | scope Slice 01 only; web/PWA desktop; no inventory or store publishing |

M0 must record verified versions, hardware/network authorization, benchmark thresholds, schema/API decisions and actual spike evidence. Open question log with owner, deadline/gate, alternatives, recommendation; no fake approvals. Source references for agent verification: https://angular.dev/ ; https://ionicframework.com/docs/angular/overview ; https://capacitorjs.com/docs ; https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core ; https://www.postgresql.org/docs/current/pgtrgm.html ; https://github.com/ggml-org/llama.cpp ; https://learn.microsoft.com/en-us/ef/core/querying/filters . These are documentation entry points, not proof of installed compatibility.
