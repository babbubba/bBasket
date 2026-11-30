\set ON_ERROR_STOP on
BEGIN;
INSERT INTO personal.receipts (id, workspace_id, status, version, created_at)
VALUES (:'receipt', :'workspace', 'Unpublished', 1, now());
INSERT INTO personal.receipt_drafts (id, workspace_id, receipt_id, status, version, created_at, updated_at)
VALUES (:'draft', :'workspace', :'receipt', 'Processing', 1, now(), now());
UPDATE personal.receipts SET working_draft_id = :'draft' WHERE id = :'receipt';
INSERT INTO processing.jobs (id, workspace_id, receipt_id, draft_id, draft_version, requested_by_user_id,
    configuration_version, status, attempt, dispatch_generation, execution_generation, call_budget, calls_used,
    checkpoint, next_attempt_at, created_at, updated_at)
SELECT :'job', workspace_id, :'receipt', :'draft', 1, user_id, 't11-stub', 'Queued', 1, 1, 0, 8, 0,
    'Queued', now(), now(), now()
FROM personal.workspace_accesses WHERE workspace_id = :'workspace';
COMMIT;
