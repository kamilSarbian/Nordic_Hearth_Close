-- Nordic Hearth Close: database roles on Neon. Run ONCE, before the first migration.
--
-- Where:  Neon SQL Editor, branch "production", database "nordic_hearth_close",
--         as neondb_owner (the default role and the owner of that database).
-- Before: replace both <...password> placeholders with two different random passwords
--         (for example: openssl rand -hex 32). Never commit them.
-- After:  the migrate-neon workflow, then docs/neon/runtime-grants.sql.
--
-- nhc_migrator  owns schema public and every table in it. Used only by the migrate-neon workflow.
-- nhc_runtime   is the API. Here it may only connect and use the schema; its table privileges
--               come from runtime-grants.sql.
--
-- Why schema public and not a dedicated one: the migrations name no schema, so a dedicated one
-- would need a different search_path on every connection, and Neon's pooler does not support
-- session-level SET. The database holds only this service, so a second schema isolates nothing.

BEGIN;

-- The editor may have another database selected; stop before changing the wrong one.
DO $$
BEGIN
    IF current_database() <> 'nordic_hearth_close' THEN
        RAISE EXCEPTION 'Wrong database: %. Select nordic_hearth_close first.', current_database();
    END IF;
END;
$$;

-- Roles created with SQL are not members of neon_superuser, unlike roles from the Neon console.
CREATE ROLE nhc_migrator WITH LOGIN NOCREATEDB NOCREATEROLE PASSWORD '<nhc_migrator password>';
CREATE ROLE nhc_runtime WITH LOGIN NOCREATEDB NOCREATEROLE PASSWORD '<nhc_runtime password>';

-- Lets neondb_owner hand over the schema here and grant on nhc_migrator's tables later.
GRANT nhc_migrator TO CURRENT_USER;

-- No implicit access for anyone else: CONNECT and TEMPORARY are granted to PUBLIC by default.
REVOKE ALL ON DATABASE nordic_hearth_close FROM PUBLIC;
GRANT CONNECT ON DATABASE nordic_hearth_close TO nhc_migrator, nhc_runtime;

ALTER SCHEMA public OWNER TO nhc_migrator;
REVOKE ALL ON SCHEMA public FROM PUBLIC;
GRANT USAGE ON SCHEMA public TO nhc_runtime;

COMMIT;
