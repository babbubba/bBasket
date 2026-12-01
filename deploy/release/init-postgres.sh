#!/bin/sh
set -eu

# The init hook runs only on an empty data volume.
BASKET_RUNTIME_PASSWORD=$(cat /run/secrets/runtime_password)
export BASKET_RUNTIME_PASSWORD
psql --username "$POSTGRES_USER" --dbname "$POSTGRES_DB" --set ON_ERROR_STOP=1 --single-transaction --file - <<'SQL'
\getenv runtime_password BASKET_RUNTIME_PASSWORD
CREATE ROLE basket_runtime LOGIN PASSWORD :'runtime_password';
REVOKE ALL ON DATABASE basket FROM PUBLIC;
GRANT CONNECT ON DATABASE basket TO basket_runtime;
REVOKE CREATE ON SCHEMA public FROM PUBLIC;

CREATE SCHEMA catalog;
CREATE SCHEMA personal;
CREATE SCHEMA processing;
CREATE SCHEMA quartz;
GRANT USAGE ON SCHEMA catalog, personal, processing, quartz TO basket_runtime;
ALTER DEFAULT PRIVILEGES IN SCHEMA catalog, personal, processing, quartz
    GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO basket_runtime;
ALTER DEFAULT PRIVILEGES IN SCHEMA catalog, personal, processing, quartz
    GRANT USAGE ON SEQUENCES TO basket_runtime;
SQL
unset BASKET_RUNTIME_PASSWORD
