# Task packet — template per delega

Persistire in session worktree/notes (sanitizzati) o consegnare come istruzione strutturata; board mantiene lock, stato e link. Non duplicare normative.

- Session ID / parent session / task ID (optional Txx.n) / owner / role
- Requested model ID + reasoning effort / execution profile / risk and short routing rationale / actual model+effort if exposed / escalation history
- Context: exact relevant sections, predecessor handoff paths; do not clone parent chat unless needed/unsupported; concise output target 300–500 words max indicative
- Authorization & gate status (no repeated functional approval), dependencies verified (evidence links); gate-closing task vs previous gates; explicit fake/manual exception if any
- Objective; scope/non-scope; R IDs; spec/ADR section pointers; frozen contract/version
- Branch/worktree/base HEAD; owned paths and shared contract locks; read-only neighboring paths
- Input fixture (synthetic or private reference), commands, expected acceptance and evidence output path
- Context budget/stop conditions; ask coordinator before out-of-scope change, schema/API changes or destructive action
- Handoff path canonico e worktree sorgente per [template](../handoffs/TEMPLATE.md), transfer to coordinator before termination; if interrupted rescue record
- Coordinator: assign/update board, review evidence and release locks; no DONE until verified.
