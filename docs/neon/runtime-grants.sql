-- Nordic Hearth Close: what the API role (nhc_runtime) may do, object by object.
--
-- Where:  Neon SQL Editor, branch "production", database "nordic_hearth_close", as neondb_owner.
-- When:   after the first migration, and again after a migration that adds a table, a function
--         or a column the API updates. Safe to run any number of times.
--
-- There are deliberately no ALTER DEFAULT PRIVILEGES: they apply one rule to every future table,
-- which would let the API write to tables it should only read. A new table stays closed to the
-- API until it is listed here; NeonRolesTests fails when a migration adds an unlisted table.
--
-- nhc_runtime can never create, alter or drop a table, or delete single rows. It can empty the
-- demo only as a whole, through reset_demo_instance, which runs with the owner's rights.

BEGIN;

REVOKE ALL ON ALL TABLES IN SCHEMA public FROM nhc_runtime;
REVOKE ALL ON ALL FUNCTIONS IN SCHEMA public FROM nhc_runtime;

-- A recorded sale never changes, except for receiving its Z report number at close.
GRANT SELECT, INSERT ON public.sales_transactions TO nhc_runtime;
GRANT UPDATE (z_report_number) ON public.sales_transactions TO nhc_runtime;
GRANT SELECT, INSERT ON public.sales_transaction_lines TO nhc_runtime;

-- Z reports are written once.
GRANT SELECT, INSERT ON public.business_day_closes TO nhc_runtime;

-- Read by the startup check for missing migrations.
GRANT SELECT ON public."__EFMigrationsHistory" TO nhc_runtime;

-- The demo reset: the API reads when it happened and may call the function, nothing more.
GRANT SELECT ON public.demo_instance TO nhc_runtime;
GRANT EXECUTE ON FUNCTION public.reset_demo_instance(timestamp with time zone) TO nhc_runtime;

COMMIT;
