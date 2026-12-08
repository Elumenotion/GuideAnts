# Data model change runbook (SQL Server and Postgres)

Follow this runbook whenever you change the data model, so the change works on both databases GuideAnts supports. It
covers the steps, what CI checks, how to back a change out, and what to do when a check fails.

Checked against commit `b754e606` (2026-12-02). If a file, test or command named here no longer exists, update this
runbook in the same PR.

## When to use it

Use it for any change that:
- adds, removes or changes an entity, property, key, index, foreign key, check constraint, view mapping or `HasData`
  seed in `GuideAntsApi.DataModel`;
- adds or edits a migration;
- adds raw SQL (`ExecuteSqlRaw`, `SqlQueryRaw`, `GetDbConnection`) or a database-specific `EF.Functions` call
  anywhere in `src/server`;
- brings in SQL Server migrations written without a Postgres counterpart, for example a merge from `upstream/main`
  ([its own section](#when-sql-server-migrations-arrive-without-a-postgres-migration)).

## How one model serves two databases

Read this once. The rest of the runbook depends on it.

- **One model.** `ApplicationDbContext` serves both databases. The `Database:Provider` setting picks one: `SqlServer`
  (the default) or `Postgres`.
- **You write the model the SQL Server way.** On Postgres only, `PostgresModelAdapter` runs at the end of
  `OnModelCreating` and translates the SQL Server details: column types, default SQL, index filters, check constraints,
  row versions, the case-insensitive collation and names over 63 characters. The SQL Server model is never changed.
- **Two sets of migrations,** one per database. Their histories are not one-to-one: Postgres starts from a single
  baseline, so the migration names on the two sides differ.

  | Database | Migrations project | Folder |
  |---|---|---|
  | SQL Server | `GuideAntsApi.DataModel` | `GuideAntsApi.DataModel/Migrations` |
  | Postgres | `GuideAntsApi.DataModel.Postgres` | `GuideAntsApi.DataModel.Postgres/Migrations` |

- **Migrations run on startup.** `Program.cs` calls `SqlServerDatabaseInitializer` or `PostgresDatabaseInitializer`,
  which apply any pending migrations.
- **The one rule:** never change the SQL that SQL Server receives to make Postgres work. Put Postgres fixes in the
  adapter or behind `Database.IsNpgsql()`.

## Prerequisites

- **.NET SDK** for the solution (the projects target `net10.0`).
- **`dotnet-ef` 9.0.11**, the version CI uses: `dotnet tool install --global dotnet-ef --version 9.0.11`.
- **Docker**, for the parity and integration tests. They start their own SQL Server and Postgres containers.
- **The SQL Server test image** `ghcr.io/elumenotion/mssql2025-express-fts:main`. It's amd64 only, so on Apple Silicon
  it runs emulated and slowly. If Docker can't pull it, run `docker login ghcr.io` first.
- **Optional:** local databases, if you want to apply migrations by hand or run the app. See
  [developer-config-guide.md → Postgres instead of SQL Server](developer-config-guide.md#postgres-instead-of-sql-server).

Run every command below from `src/server` unless it says otherwise.

## Procedure

### 1. Make the model change

Write it once, in `ApplicationDbContext` or the entity classes. Stay within what the adapter translates:

| What you write | What happens on Postgres | Do this |
|---|---|---|
| `HasMaxLength`, `IsUnicode`, `HasPrecision` | The adapter gives the column the same length SQL Server would | **Preferred** for sizing columns |
| `HasColumnType("nvarchar(max)")`, `("varbinary(max)")`, `("vector(1536)")` | Becomes `text`, `bytea` or a pgvector column | Fine |
| `HasColumnType("decimal(p,s)")` | Postgres accepts it as written | Fine |
| Any other `HasColumnType` (`datetime2`, `nvarchar(50)`, `varchar(max)`, `datetimeoffset`, `xml`, `bit`) | Passed through unchanged, and Postgres rejects it | Use the facets above instead, or add a mapping to `ColumnTypes` in `PostgresModelAdapter` |
| `HasDefaultValueSql("GETUTCDATE()")` or `("NEWID()")` | Becomes `statement_timestamp()` or `gen_random_uuid()` | Fine |
| Any other `HasDefaultValueSql` (`SYSUTCDATETIME()`, `GETDATE()`, `NEWSEQUENTIALID()`) | Passed through unchanged, and the Postgres migration fails | Use one of the two above, a constant with `HasDefaultValue`, or add a mapping to `DefaultValueSql` in the adapter |
| Index filters and check constraints with `[Column]` or bare column names | The quoting is rewritten to `"Column"` | Fine. Only the quoting is rewritten: T-SQL functions such as `LEN()` or `ISNULL()` inside the expression are not, so write expressions both databases accept (`IS NOT NULL`, `IN (...)`, `<>`) |
| Covering index | Use `SqlServerIncludeProperties`, not `IncludeProperties` (that one is ambiguous and won't compile) | Becomes a Postgres `INCLUDE` index |
| `IsRowVersion()` on a `byte[]` | Mapped to Postgres's `xmin` system column | Nothing to do |
| `DateTime` and string properties | Dates are stored as UTC, cut to whole microseconds; U+0000 in text is stored as U+FFFD; every text column uses the case-insensitive `guideants_ci` collation | Nothing to do in the model; see [step 7](#7-check-the-code-that-reads-and-writes-it) for raw SQL |
| A name over 63 characters (table, column, index, constraint) | Shortened to 54 characters plus a hash | Keep it under 63 if code recognizes it by name in an error message |
| `ToView(...)` (a view mapping) | EF doesn't create views on either database | Write the view by hand in both migrations ([step 5](#5-port-what-ef-doesnt-generate)) |

### 2. Run the model guard tests

These need no Docker:

```bash
dotnet test GuideAntsApi.Tests/GuideAntsApi.Tests.csproj --filter "FullyQualifiedName~GuideAntsApi.Tests.DataModel"
```

They build the Postgres model and fail when a SQL Server column type leaks through, a text column lacks the collation,
a filter keeps T-SQL quoting, a name is over 63 characters, or the SQL Server model was changed. Fix any failure before
you generate migrations.

### 3. Generate both migrations, with the same name

```bash
dotnet ef migrations add <Name> --project GuideAntsApi.DataModel/GuideAntsApi.DataModel.csproj --startup-project GuideAntsApi/GuideAntsApi.csproj
dotnet ef migrations add <Name> --project GuideAntsApi.DataModel.Postgres/GuideAntsApi.DataModel.Postgres.csproj --startup-project GuideAntsApi/GuideAntsApi.csproj -- --provider Postgres
```

- Neither command needs a running database.
- The `--provider` argument picks the database. Without it, the `Database:Provider` / `Database__Provider`
  environment variable decides, and then SQL Server. If your shell sets `Database__Provider=Postgres`, add
  `-- --provider SqlServer` to the first command.

### 4. Review the Postgres migration

Open `GuideAntsApi.DataModel.Postgres/Migrations/<timestamp>_<Name>.cs`. Expect:
- text columns as `character varying(n)` or `text`, each with `collation: "guideants_ci"`;
- dates as `timestamp with time zone`, with defaults `statement_timestamp()` or `gen_random_uuid()`;
- a row version as `xmin = table.Column<uint>(type: "xid", rowVersion: true, ...)`. Leave it in: Npgsql maps it to
  the system column and doesn't create a real one.

Stop if you see any SQL Server spelling: `nvarchar`, `datetime2`, `uniqueidentifier`, `bit`, `GETUTCDATE`, `NEWID` or
`[brackets]`. Fix the model ([step 1](#1-make-the-model-change)), remove both migrations
([Backing out](#before-it-is-merged)) and generate them again.

Then put the two migrations side by side. They should add the same tables, columns, indexes and foreign keys.

### 5. Port what EF doesn't generate

EF writes both migrations from the model, but not raw SQL. For every `migrationBuilder.Sql(...)` in the SQL Server
migration, write the Postgres version in the Postgres migration, in both `Up` and `Down`.

| What | SQL Server side | Postgres side | Checked by |
|---|---|---|---|
| A view mapped with `ToView` (today: `ConversationCurrentState`) | `CREATE OR ALTER VIEW` | `CREATE OR REPLACE VIEW` works only if the columns stay the same or new ones are added at the end. Otherwise `DROP VIEW`, then `CREATE VIEW` | `Same_views` compares column names and types only. **The view's query is not checked:** compare the two by hand |
| Seed rows inserted with SQL instead of `HasData` | `INSERT ...` | The same rows, in Postgres SQL | `Every_table_has_the_same_rows_after_a_fresh_migrate`. If the rows get their ids from `NEWID()`, add the table and a unique natural key to `GeneratedIdNaturalKeys` in `SeedDataParityTests` |
| Full-text search | Full-text index | A generated `tsvector` column and a GIN index (example: `AddDocumentChunkFullText`) | `Postgres_full_text_column_stands_in_for_the_sql_server_full_text_index`, `Postgres_full_text_migration_rolls_back_and_reapplies` |
| A new NO ACTION foreign key that a cascade delete could outrun | Nothing | `ALTER TABLE "<Table>" ALTER CONSTRAINT "<FK name>" DEFERRABLE INITIALLY DEFERRED;` | `Postgres_defers_exactly_the_no_action_checks_a_cascade_of_the_same_delete_could_outrun`. It pins the exact list of such keys, so update its expected list too |

When you write Postgres SQL by hand:
- **Quote every identifier,** as in `"DocumentChunks"."Content"`. Postgres folds unquoted names to lower case, so they
  won't match EF's tables.
- **No regular expressions or `ILIKE` on `guideants_ci` columns:** Postgres rejects them. Add `COLLATE "C"` where you
  need one.
- **Write the `Down` method on both sides.**

### 6. Check both migration sets match the model

```bash
dotnet ef migrations has-pending-model-changes --project GuideAntsApi.DataModel/GuideAntsApi.DataModel.csproj --startup-project GuideAntsApi/GuideAntsApi.csproj
dotnet ef migrations has-pending-model-changes --project GuideAntsApi.DataModel.Postgres/GuideAntsApi.DataModel.Postgres.csproj --startup-project GuideAntsApi/GuideAntsApi.csproj -- --provider Postgres
```

Both must report no changes and exit with 0. This is what CI's `migrations-in-sync` job runs.

### 7. Check the code that reads and writes it

Skip this step if you only changed the model. If you changed queries or services:
- **LINQ is translated for each database,** so ordinary queries need nothing. Avoid SQL Server-only `EF.Functions`
  (`DateDiffDay`, `Contains`, `FreeText`) unless you branch on `Database.IsNpgsql()`, as `UsageService` does.
- **Raw SQL** has to be written for both databases, behind `Database.IsNpgsql()`. It skips the model's value
  conversions, so on Postgres:
  - pass `DateTime` values with `Kind = Utc`;
  - expect stored dates to keep whole microseconds only;
  - don't write U+0000 in text;
  - don't set `Size` on an `NpgsqlParameter`, because Npgsql cuts the value to it.
- **Errors:** use `DatabaseErrors` (`IsForeignKeyViolation`, `IsSerializationFailure`, `TryGetProviderError`), not
  `SqlException.Number`.
- **Serializable transactions:** where SQL Server makes a conflicting transaction wait, Postgres aborts it with
  `40001`. Run the work inside `CreateExecutionStrategy()` and clear the change tracker before the retry, as
  `AdminUserService` does.
- **Tests:** where behaviour could differ between the databases, add a test under
  `GuideAntsApi.IntegrationTests/DatabaseBehavior/`. It runs on both in CI.

Every existing database-specific site is listed in
[postgres-parity-report.md → SQL Server-specific code inventory](postgres-parity-report.md#sql-server-specific-code-inventory).
Add yours to it.

### 8. Check the copy tool still handles the schema

The SQL Server → Postgres copy tool (`GuideAntsApi.DatabaseCopy`) builds its plan from the two models, so new tables
and columns need nothing. Two cases do:
- **A new Postgres column type** that isn't in `SupportedStoreTypes` (`GuideAntsApi.DatabaseCopy/CopyPlanBuilder.cs`),
  for example `jsonb`, `date` or `interval`. Add it there and handle its conversion in `ColumnConversion.cs`.
  Otherwise the tool refuses to run.
- **A new check constraint.** The copy tests write a generated row into every table. If that row breaks the
  constraint, add a value that satisfies it to `Overrides` in
  `GuideAntsApi.DatabaseParity.Tests/DatabaseCopy/CopySourceSeeder.cs`.

The parity tests in the next step cover both.

### 9. Run the tests on both databases

```bash
export GA_INTEGRATION_TEST_MSSQL_IMAGE=ghcr.io/elumenotion/mssql2025-express-fts:main

# Schema, seed and copy parity: starts both databases
dotnet test GuideAntsApi.DatabaseParity.Tests/GuideAntsApi.DatabaseParity.Tests.csproj

# Integration tests, once per database
dotnet test GuideAntsApi.IntegrationTests/GuideAntsApi.IntegrationTests.csproj
GA_INTEGRATION_TEST_DB_PROVIDER=Postgres dotnet test GuideAntsApi.IntegrationTests/GuideAntsApi.IntegrationTests.csproj
```

- **For a quicker first pass,** add `--filter "FullyQualifiedName~DatabaseBehavior"` to the integration runs. That
  runs only the tests that compare database behaviour. Run the full suites before you open the PR.
- **Expect SQL Server to be slower on Apple Silicon.** Its image runs emulated: a full integration run took about
  3½ minutes there, against about 1½ minutes on Postgres.
- **Known flaky tests:** three integration tests fail now and then because of timing, not the database (parity
  report rows 53 and 54). CI reruns exactly those once. If one of them fails locally, rerun it before you
  investigate. Any other failure is real.

### 10. Optional: try it against a real Postgres

From the repository root, start a local Postgres (Postgres 18 or later, with pgvector, on port 5433):

```bash
docker compose -f docker/docker-compose.pgsql.yml up -d
```

Then, from `src/server`, run the app on it. It creates the database if needed and applies the Postgres migrations on
startup:

```bash
Database__Provider=Postgres \
ConnectionStrings__DefaultConnection="Host=localhost;Port=5433;Database=guideants-dev;Username=guideants;Password=YourStrong!Passw0rd" \
  dotnet run --project GuideAntsApi
```

Exercise the feature you changed.

### 11. Record differences and open the PR

- **New behaviour differences:** if you found one, fixed or accepted, add a row to
  [postgres-parity-report.md → Differences](postgres-parity-report.md#differences), with the test that proves it.
- **The PR description:** name both migrations.
- **CI jobs that must pass:**

  | Job | What it proves |
  |---|---|
  | `server-unit-test` | The model guard tests, among the other unit tests |
  | `migrations-in-sync` | Neither database has model changes without a migration |
  | `database-parity` | Both databases, migrated from empty, have the same tables, columns, indexes, foreign keys and seed rows, and the copy tool round-trips every table |
  | `server-integration-test (SqlServer)` | The app works on SQL Server |
  | `server-integration-test (Postgres)` | The app works on Postgres |

## When SQL Server migrations arrive without a Postgres migration

This happens after a merge from a branch that doesn't carry the Postgres work, such as `upstream/main`. Right after the
merge:

1. **Check for missing Postgres migrations** with the Postgres command from [step 6](#6-check-both-migration-sets-match-the-model).
   If it reports no changes, you're done.
2. **List the SQL Server migrations the merge brought in:**
   ```bash
   git diff --name-only ORIG_HEAD HEAD -- GuideAntsApi.DataModel/Migrations
   ```
3. **Check them for raw SQL:**
   ```bash
   git diff ORIG_HEAD HEAD -- GuideAntsApi.DataModel/Migrations | grep -n "migrationBuilder.Sql"
   ```
4. **Generate one catch-up Postgres migration** with the Postgres command from [step 3](#3-generate-both-migrations-with-the-same-name),
   for example `SyncWithUpstream<yyyyMMdd>`. Don't add a SQL Server migration: those came with the merge.
5. **Port the raw SQL** found in step 3 into the catch-up migration ([step 5](#5-port-what-ef-doesnt-generate)).
6. **Continue from [step 4](#4-review-the-postgres-migration)** of the procedure.

`SyncWithUpstreamModel` (commit `891471b7`) is a worked example.

## Backing out a change

### Before it is merged

Remove the migration from **both** projects. Never leave one side behind.

1. **If you applied it to a local database,** move that database back to the migration before it first. The previous
   migration's name differs between the two projects, so list each side first:
   ```bash
   dotnet ef migrations list --project GuideAntsApi.DataModel/GuideAntsApi.DataModel.csproj --startup-project GuideAntsApi/GuideAntsApi.csproj
   dotnet ef migrations list --project GuideAntsApi.DataModel.Postgres/GuideAntsApi.DataModel.Postgres.csproj --startup-project GuideAntsApi/GuideAntsApi.csproj -- --provider Postgres

   dotnet ef database update <PreviousSqlServerMigration> --project GuideAntsApi.DataModel/GuideAntsApi.DataModel.csproj --startup-project GuideAntsApi/GuideAntsApi.csproj
   dotnet ef database update <PreviousPostgresMigration> --project GuideAntsApi.DataModel.Postgres/GuideAntsApi.DataModel.Postgres.csproj --startup-project GuideAntsApi/GuideAntsApi.csproj -- --provider Postgres
   ```
2. **Remove both migrations:**
   ```bash
   dotnet ef migrations remove --project GuideAntsApi.DataModel/GuideAntsApi.DataModel.csproj --startup-project GuideAntsApi/GuideAntsApi.csproj
   dotnet ef migrations remove --project GuideAntsApi.DataModel.Postgres/GuideAntsApi.DataModel.Postgres.csproj --startup-project GuideAntsApi/GuideAntsApi.csproj -- --provider Postgres
   ```
3. **Revert the model change,** then run [step 6](#6-check-both-migration-sets-match-the-model) to confirm both sides
   are clean.

### After it has shipped

- **Don't edit or delete a shipped migration** in either project. Installs that already applied it would no longer
  match.
- **Add a new pair of migrations that undoes the change,** following the procedure above.
- **EF never runs a `Down` method by itself.** Installs apply the new pair on their next startup. Still write `Down`
  correctly on both sides, so a developer can step a database back with `database update`.

## When a check fails

| Failure | Likely cause | Fix |
|---|---|---|
| `migrations-in-sync`, or `has-pending-model-changes` exits non-zero | A model change without a migration on that side | [Step 3](#3-generate-both-migrations-with-the-same-name) for the missing side |
| `No_sqlserver_column_types_remain` | An explicit SQL Server type in `HasColumnType` | Use `HasMaxLength` / `IsUnicode` / `HasPrecision`, or add a mapping to `ColumnTypes` in the adapter |
| The Postgres migration fails with `42883: function ... does not exist` | Default SQL other than `GETUTCDATE()` / `NEWID()`, or a T-SQL function in a filter or check constraint | Use the supported defaults, or write the expression so both databases accept it ([step 1](#1-make-the-model-change)) |
| The Postgres migration fails with `42601: syntax error` | T-SQL syntax in a filter, a check constraint or hand-written SQL | Same as above. In raw SQL, quote identifiers with `"..."` |
| `Same_tables`, `Same_columns`, `Same_indexes` or `Same_foreign_keys` | The two migrated schemas differ: usually a hand-edited migration, or raw SQL on one side only | The failure message lists the differing lines. Make the two migrations match |
| `Every_table_has_the_same_rows_after_a_fresh_migrate` | Seed rows inserted with SQL on one side only, or rows whose ids come from `NEWID()` | Port the inserts ([step 5](#5-port-what-ef-doesnt-generate)), or add the table to `GeneratedIdNaturalKeys` |
| `Postgres_defers_exactly_the_no_action_checks_a_cascade_of_the_same_delete_could_outrun` | The change added or removed a foreign key that a cascade delete can outrun | Add (or drop) `DEFERRABLE INITIALLY DEFERRED` in the Postgres migration, and update the test's pinned list |
| `Every_table_in_the_model_has_a_values_row_and_a_nulls_row`, or a copy test fails inserting a row | A new check constraint that the generated row breaks | Add a value to `Overrides` in `CopySourceSeeder` ([step 8](#8-check-the-copy-tool-still-handles-the-schema)) |
| The copy tool says `<Table>.<Column> has store type <type>, which the copy doesn't support.` | A new Postgres column type | Add it to `SupportedStoreTypes` and `ColumnConversion` ([step 8](#8-check-the-copy-tool-still-handles-the-schema)) |
| `0A000: nondeterministic collations are not supported for ILIKE` (or for regular expressions) | `EF.Functions.ILike` or `Regex.IsMatch` on a text column | Use `Contains` or `StartsWith`: they already ignore case on both databases. In raw SQL, add `COLLATE "C"` |
| `40001: could not serialize access ...` | A serializable transaction conflicted, and Postgres aborts one side where SQL Server would wait | Retry through the execution strategy and clear the change tracker ([step 7](#7-check-the-code-that-reads-and-writes-it)) |
| `Cannot write DateTime with Kind=Unspecified to PostgreSQL type 'timestamp with time zone'` | A non-UTC `DateTime` passed to raw SQL | Pass `DateTime.UtcNow`, or call `DateTime.SpecifyKind(value, DateTimeKind.Utc)` |
| A test fails on both databases | Not a Postgres problem | Check the known flaky tests ([step 9](#9-run-the-tests-on-both-databases)), then debug it as usual |

## When to stop and ask

Raise it in the PR, and don't merge, when:
- the only fix you can find changes the SQL that SQL Server receives;
- the two databases behave differently and you can't make them match. Whether to accept the difference is a team
  decision. Accepted differences are recorded in the parity report with the test that proves them;
- the CI retry list of flaky tests would need a new entry. Add one only with a parity report row that explains the
  race.

## Reference

- [EF_COMMANDS.md](../src/server/GuideAntsApi.DataModel/EF_COMMANDS.md): every EF command for both databases.
- [postgres-parity-report.md](postgres-parity-report.md): every known difference between the two databases, the
  [code inventory](postgres-parity-report.md#sql-server-specific-code-inventory) and the
  [ongoing cost](postgres-parity-report.md#ongoing-cost).
- [developer-config-guide.md → Postgres instead of SQL Server](developer-config-guide.md#postgres-instead-of-sql-server):
  setup, settings and launchers.
- `src/server/GuideAntsApi.DataModel/Database/PostgresModelAdapter.cs`: what the model translation covers.
