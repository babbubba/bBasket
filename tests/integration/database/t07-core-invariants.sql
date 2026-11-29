\set ON_ERROR_STOP on
BEGIN;

CREATE FUNCTION pg_temp.expect_schema_error(command text, expected_state text, expected_constraint text DEFAULT NULL)
RETURNS void LANGUAGE plpgsql AS $function$
DECLARE
  actual_state text;
  actual_constraint text;
BEGIN
  BEGIN
    EXECUTE command;
  EXCEPTION WHEN OTHERS THEN
    GET STACKED DIAGNOSTICS actual_state = RETURNED_SQLSTATE, actual_constraint = CONSTRAINT_NAME;
    IF actual_state = expected_state AND (expected_constraint IS NULL OR actual_constraint = expected_constraint) THEN
      RETURN;
    END IF;
    RAISE;
  END;
  RAISE EXCEPTION 'Expected SQLSTATE % (constraint %) for %', expected_state, expected_constraint, command;
END;
$function$;

DO $fixture$
DECLARE
  workspace_a constant uuid := gen_random_uuid();
  workspace_b constant uuid := gen_random_uuid();
  user_a constant uuid := gen_random_uuid();
  user_b constant uuid := gen_random_uuid();
  receipt_a constant uuid := gen_random_uuid();
  receipt_b constant uuid := gen_random_uuid();
  receipt_a_other constant uuid := gen_random_uuid();
  draft_a constant uuid := gen_random_uuid();
  draft_b constant uuid := gen_random_uuid();
  revision_a constant uuid := gen_random_uuid();
  correction_a constant uuid := gen_random_uuid();
  revision_a_other constant uuid := gen_random_uuid();
  line_a constant uuid := gen_random_uuid();
  next_line_a constant uuid := gen_random_uuid();
  line_b constant uuid := gen_random_uuid();
  line_version_a constant uuid := gen_random_uuid();
  published_line_a constant uuid := gen_random_uuid();
  fragment_a constant uuid := gen_random_uuid();
  discount_fragment_a constant uuid := gen_random_uuid();
  allocated_fragment_a constant uuid := gen_random_uuid();
  fragment_b constant uuid := gen_random_uuid();
  base_component_a constant uuid := gen_random_uuid();
  discount_component_a constant uuid := gen_random_uuid();
  product_one constant uuid := gen_random_uuid();
  product_two constant uuid := gen_random_uuid();
  format_one constant uuid := gen_random_uuid();
  authorization_a constant uuid := gen_random_uuid();
  authorization_b constant uuid := gen_random_uuid();
  catalog_authorization_a constant uuid := gen_random_uuid();
BEGIN
  -- Test-only principal/workspace seed. The migration itself creates no accounts.
  INSERT INTO personal.workspaces (id, name, is_active)
    VALUES (workspace_a, 'Fixture A', true), (workspace_b, 'Fixture B', true);
  INSERT INTO personal.asp_net_users
    (id, user_name, normalized_user_name, is_active, email_confirmed, phone_number_confirmed,
     two_factor_enabled, lockout_enabled, access_failed_count)
    VALUES (user_a, 'fixture-a', 'FIXTURE-A', true, false, false, false, false, 0),
           (user_b, 'fixture-b', 'FIXTURE-B', true, false, false, false, false, 0);
  INSERT INTO personal.workspace_accesses (workspace_id, user_id, is_active)
    VALUES (workspace_a, user_a, true), (workspace_b, user_b, true);
  INSERT INTO personal.account_grants (user_id, capability, is_active)
    VALUES (user_a, 'CatalogCurator', true);

  INSERT INTO catalog.commercial_products (id, canonical_name, is_verified)
    VALUES (product_one, 'Synthetic product one', true), (product_two, 'Synthetic product two', true);
  INSERT INTO catalog.product_formats (id, product_id, version, net_quantity, net_unit, sale_unit, valid_from, is_verified)
    VALUES (format_one, product_one, 1, 0.400000, 'kg', 'pack', DATE '2026-01-01', true);
  IF EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = 'catalog' AND column_name = 'workspace_id') THEN
    RAISE EXCEPTION 'Global catalog gained a private owner';
  END IF;
  IF (SELECT count(*) FROM pg_extension WHERE extname IN ('pg_trgm', 'btree_gist')) <> 2 THEN
    RAISE EXCEPTION 'Required PostgreSQL extensions are missing';
  END IF;

  INSERT INTO personal.receipts (id, workspace_id, status, version, created_at)
    VALUES (receipt_a, workspace_a, 'Unpublished', 1, now()),
           (receipt_b, workspace_b, 'Unpublished', 1, now()),
           (receipt_a_other, workspace_a, 'Unpublished', 1, now());
  INSERT INTO personal.receipt_drafts (id, workspace_id, receipt_id, status, version, created_at, updated_at)
    VALUES (draft_a, workspace_a, receipt_a, 'Draft', 1, now(), now()),
           (draft_b, workspace_b, receipt_b, 'Draft', 1, now(), now());
  UPDATE personal.receipts SET working_draft_id = draft_a WHERE id = receipt_a;
  PERFORM pg_temp.expect_schema_error(format(
    'UPDATE personal.receipts SET working_draft_id = %L WHERE id = %L', draft_b, receipt_a),
    '23503', 'fk_receipts_working_draft');
  PERFORM pg_temp.expect_schema_error(format(
    'UPDATE personal.receipts SET working_draft_id = %L WHERE id = %L', draft_a, receipt_a_other),
    '23503', 'fk_receipts_working_draft');
  PERFORM pg_temp.expect_schema_error(format(
    'INSERT INTO personal.receipt_drafts (id,workspace_id,receipt_id,status,version,created_at,updated_at)
     VALUES (gen_random_uuid(),%L,%L,''NeedsReview'',1,now(),now())', workspace_a, receipt_a),
    '23505', 'ux_receipt_drafts_one_working');

  INSERT INTO personal.receipt_line_identities (id, workspace_id, receipt_id, created_at)
    VALUES (line_a, workspace_a, receipt_a, now()), (next_line_a, workspace_a, receipt_a, now()),
           (line_b, workspace_b, receipt_b, now());
  INSERT INTO personal.receipt_line_versions (id, workspace_id, receipt_id, snapshot_id, is_published,
    line_identity_id, sequence, kind, product_id, format_id, quantity, printed_unit_price,
    quantity_source, unit_price_source, resolution_source)
    VALUES (line_version_a, workspace_a, receipt_a, draft_a, false, line_a, 0, 'Product', product_one, format_one,
            1.000001, 1.2345, 'Manual', 'Manual', 'Manual'),
           (gen_random_uuid(), workspace_b, receipt_b, draft_b, false, line_b, 0, 'Product', product_one, format_one,
            1, 1.23, 'Manual', 'Manual', 'Manual');
  IF NOT EXISTS (
    SELECT 1 FROM personal.receipt_line_versions
    WHERE id = line_version_a AND draft_id = draft_a AND revision_id IS NULL
      AND quantity = 1.000001 AND printed_unit_price = 1.2345
  ) THEN
    RAISE EXCEPTION 'Draft parent or decimal precision changed';
  END IF;
  PERFORM pg_temp.expect_schema_error(format(
    'UPDATE personal.receipt_line_versions SET product_id = %L WHERE id = %L', product_two, line_version_a), '23503');
  PERFORM pg_temp.expect_schema_error(format(
    'UPDATE personal.receipt_line_versions SET line_identity_id = %L WHERE id = %L', line_b, line_version_a),
    '23503', 'fk_line_versions_identity');

  INSERT INTO personal.raw_printed_fragments (id, workspace_id, receipt_id, snapshot_id, is_published, origin, kind, sequence, raw_text)
    VALUES (fragment_a, workspace_a, receipt_a, draft_a, false, 'Manual', 'Product', 0, 'riga sintetica'),
           (discount_fragment_a, workspace_a, receipt_a, draft_a, false, 'Manual', 'Discount', 1, 'sconto sintetico'),
           (allocated_fragment_a, workspace_a, receipt_a, draft_a, false, 'Manual', 'Product', 2, 'frammento ripartito'),
           (fragment_b, workspace_b, receipt_b, draft_b, false, 'Manual', 'Product', 0, 'privato B');
  PERFORM pg_temp.expect_schema_error(format(
    'UPDATE personal.raw_printed_fragments SET origin = ''Printed'' WHERE id = %L', fragment_a),
    '23514', 'ck_fragments_origin');
  INSERT INTO personal.economic_components
    (id, workspace_id, receipt_id, snapshot_id, is_published, primary_source_fragment_id, line_version_id,
     event_key, kind, signed_amount, inclusion, parent_component_id, attribution, reason)
    VALUES (base_component_a, workspace_a, receipt_a, draft_a, false, fragment_a, line_version_a,
            'base', 'Base', 8.00, 'Counted', NULL, 'Unknown', NULL),
           (discount_component_a, workspace_a, receipt_a, draft_a, false, discount_fragment_a, line_version_a,
            'discount', 'Discount', -2.00, 'IncludedInOther', base_component_a, 'General', 'incluso nella base');
  PERFORM pg_temp.expect_schema_error(format(
    'UPDATE personal.economic_components SET primary_source_fragment_id = %L WHERE id = %L', fragment_b, base_component_a),
    '23503', 'fk_economic_components_fragment');
  PERFORM pg_temp.expect_schema_error(format(
    'UPDATE personal.economic_components SET event_key = ''base'' WHERE id = %L', discount_component_a),
    '23505', 'ux_economic_components_event');
  PERFORM pg_temp.expect_schema_error(format(
    'UPDATE personal.economic_components SET inclusion = ''Unknown'' WHERE id = %L', base_component_a),
    '23503', 'fk_economic_components_counted_parent');
  IF (SELECT sum(signed_amount) FROM personal.economic_components
      WHERE snapshot_id = draft_a AND inclusion = 'Counted') <> 8.00 THEN
    RAISE EXCEPTION 'Included discount changed the canonical sum';
  END IF;
  INSERT INTO personal.economic_components (id, workspace_id, receipt_id, snapshot_id, is_published,
    primary_source_fragment_id, source_allocation, event_key, kind, signed_amount, inclusion, attribution)
    VALUES (gen_random_uuid(), workspace_a, receipt_a, draft_a, false, allocated_fragment_a, 0, 'split-0', 'Base', 1.00, 'Counted', 'Unknown'),
           (gen_random_uuid(), workspace_a, receipt_a, draft_a, false, allocated_fragment_a, 1, 'split-1', 'Base', 2.00, 'Counted', 'Unknown');
  PERFORM pg_temp.expect_schema_error(format(
    'INSERT INTO personal.economic_components (id,workspace_id,receipt_id,snapshot_id,is_published,primary_source_fragment_id,
      event_key,kind,signed_amount,inclusion,attribution)
      VALUES (gen_random_uuid(),%L,%L,%L,false,%L,''entire-source'',''Base'',3.00,''Counted'',''Unknown'')',
    workspace_a, receipt_a, draft_a, allocated_fragment_a), '23P01', 'ex_economic_components_counted_source');

  INSERT INTO personal.receipt_revisions (id, workspace_id, receipt_id, previous_revision_id, revision_number,
    published_by_user_id, published_at, reconciliation_status, purchase_date, currency, declared_total, computed_due)
    VALUES (revision_a, workspace_a, receipt_a, NULL, 1, user_a, now(), 'Reconciled', DATE '2026-01-01', 'EUR', 8.00, 8.00),
           (correction_a, workspace_a, receipt_a, revision_a, 2, user_a, now(), 'Reconciled', DATE '2026-01-01', 'EUR', 8.00, 8.00),
           (revision_a_other, workspace_a, receipt_a_other, NULL, 1, user_a, now(), 'Reconciled', DATE '2026-01-01', 'EUR', 0, 0);
  PERFORM pg_temp.expect_schema_error(format(
    'UPDATE personal.receipts SET status = ''Active'', published_revision_id = %L WHERE id = %L', revision_a_other, receipt_a),
    '23503', 'fk_receipts_published_revision');
  UPDATE personal.receipts SET status = 'Active', published_revision_id = revision_a, working_draft_id = NULL WHERE id = receipt_a;
  UPDATE personal.receipt_drafts SET status = 'Published', version = 2 WHERE id = draft_a;
  PERFORM pg_temp.expect_schema_error(format(
    'UPDATE personal.receipt_drafts SET status = ''Draft'' WHERE id = %L', draft_a),
    '23514', 'ck_receipt_draft_terminal');
  PERFORM pg_temp.expect_schema_error(format(
    'UPDATE personal.receipt_revisions SET declared_total = 1 WHERE id = %L', revision_a),
    '23514', 'ck_receipt_revision_immutable');

  INSERT INTO personal.receipt_line_versions (id, workspace_id, receipt_id, snapshot_id, is_published, line_identity_id,
    sequence, kind, quantity_source, unit_price_source, resolution_source)
    VALUES (published_line_a, workspace_a, receipt_a, revision_a, true, line_a, 0, 'Product', 'Manual', 'Manual', 'Manual'),
           (gen_random_uuid(), workspace_a, receipt_a, correction_a, true, next_line_a, 0, 'Product', 'Manual', 'Manual', 'Manual');
  PERFORM pg_temp.expect_schema_error(format(
    'UPDATE personal.receipt_line_versions SET raw_text = ''changed'' WHERE id = %L', published_line_a),
    '23514', 'ck_line_versions_published');
  INSERT INTO personal.receipt_line_lineage (workspace_id, receipt_id, revision_id, old_line_identity_id, new_line_identity_id, relation, reason)
    VALUES (workspace_a, receipt_a, correction_a, line_a, next_line_a, 'Replacement', 'correzione sintetica');
  PERFORM pg_temp.expect_schema_error(format(
    'INSERT INTO personal.receipt_line_lineage (workspace_id,receipt_id,revision_id,old_line_identity_id,new_line_identity_id,relation,reason)
    VALUES (%L,%L,%L,%L,%L,''Replacement'',''direzione invalida'')', workspace_a, receipt_a, revision_a, next_line_a, line_a),
    '23514', 'ck_lineage_preceding_revision');

  INSERT INTO personal.contribution_authorizations (id, workspace_id, type, version, is_current, is_authorized, decided_by_user_id, decided_at)
    VALUES (authorization_a, workspace_a, 'Price', 1, true, false, user_a, now()),
           (authorization_b, workspace_b, 'Price', 1, true, false, user_b, now()),
           (catalog_authorization_a, workspace_a, 'Catalog', 1, true, false, user_a, now());
  PERFORM pg_temp.expect_schema_error(format(
    'INSERT INTO personal.contribution_authorizations (id,workspace_id,type,version,is_current,is_authorized,decided_by_user_id,decided_at)
    VALUES (gen_random_uuid(),%L,''Price'',2,true,true,%L,now())', workspace_a, user_a),
    '23505', 'ux_contribution_authorization_current');
  INSERT INTO personal.price_observation_sources
    (id, workspace_id, receipt_id, revision_id, line_identity_id, line_version_id, authorization_id, rule_version, status, updated_at)
    VALUES (gen_random_uuid(), workspace_a, receipt_a, revision_a, line_a, published_line_a,
            authorization_a, 'price-rule-v1', 'PendingAuthorization', now());
  PERFORM pg_temp.expect_schema_error(format(
    'UPDATE personal.price_observation_sources SET authorization_id = %L WHERE revision_id = %L', authorization_b, revision_a),
    '23503', 'fk_price_sources_authorization');
  PERFORM pg_temp.expect_schema_error(format(
    'UPDATE personal.price_observation_sources SET authorization_id = %L WHERE revision_id = %L', catalog_authorization_a, revision_a),
    '23503', 'fk_price_sources_authorization');
  PERFORM pg_temp.expect_schema_error(format(
    'UPDATE personal.price_observation_sources SET line_version_id = %L WHERE revision_id = %L', line_version_a, revision_a),
    '23503', 'fk_price_sources_line_revision');
  PERFORM pg_temp.expect_schema_error(format(
    'INSERT INTO personal.price_observation_sources
      (id,workspace_id,receipt_id,revision_id,line_identity_id,line_version_id,rule_version,status,updated_at)
    VALUES (gen_random_uuid(),%L,%L,%L,%L,%L,''price-rule-v1'',''PendingAuthorization'',now())',
    workspace_a, receipt_a, revision_a, line_a, published_line_a), '23505', 'ux_price_sources_snapshot_rule');

  UPDATE personal.receipts SET status = 'Voided' WHERE id = receipt_a;
  PERFORM pg_temp.expect_schema_error(format(
    'UPDATE personal.receipts SET status = ''Active'' WHERE id = %L', receipt_a),
    '23514', 'ck_receipt_void_terminal');
END;
$fixture$;

ROLLBACK;
