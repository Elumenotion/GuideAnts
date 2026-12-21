using FluentAssertions;
using GuideAntsApi.BackgroundJobs.Services.Search;
using GuideAntsApi.DatabaseParity.Tests.Infrastructure;
using GuideAntsApi.DataModel.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace GuideAntsApi.DatabaseParity.Tests;

/// <summary>
/// The schema that the Postgres migrations build matches the one the SQL Server migrations build,
/// compared through <see cref="SchemaSnapshot"/>'s provider-neutral categories. SQL Server names are compared
/// after <see cref="PostgresModelAdapter.ShortenIdentifier"/>, the adapter's mapping for names over 63 characters.
/// </summary>
[TestClass]
public sealed class SchemaParityTests
{
    /// <summary>
    /// Raw-SQL backup of the rows that migration 20260414183022 (RemoveApplicationSettingsConfigModeAndProviderRouting)
    /// rewrote. It is not in the model and no code reads it; a new Postgres database has nothing to back up.
    /// </summary>
    internal const string SqlServerBackupTable = "ApplicationSettingsBackup_20260414_ProviderRouting";

    /// <summary>
    /// Migration 20260625193000 (AddConversationTurnTraceCapture) has no designer file, so SQL Server's migrations SQL
    /// generator had no model to read, treated the column as nullable and added <c>WHERE [ConversationTurnId] IS NOT NULL</c>.
    /// The column is NOT NULL, so the filter changes nothing, and the model (and so Postgres) has none.
    /// </summary>
    private static readonly (string Table, string Index, string Column) NoOpSqlServerFilter =
        ("ConversationTurnTraces", "IX_ConversationTurnTraces_ConversationTurnId", "ConversationTurnId");

    /// <summary>
    /// Postgres's full-text search over <c>DocumentChunks.Content</c> (migration AddDocumentChunkFullText): a
    /// generated <c>tsvector</c> column and its GIN index, neither in the model. They stand in for SQL Server's
    /// full-text index on the same column, which lives in the <c>DocumentChunks_Catalog</c> full-text catalog, outside
    /// <c>sys.columns</c> and <c>sys.indexes</c>, so the snapshot sees neither side.
    /// <see cref="Postgres_full_text_column_stands_in_for_the_sql_server_full_text_index"/> checks both.
    /// </summary>
    internal static readonly (string Table, string Column, string Index) PostgresFullTextObjects =
        ("DocumentChunks", "ContentTsv", "IX_DocumentChunks_ContentTsv");

    /// <summary>
    /// The same stand-in for the scoped conversation search (migration AddConversationMessageFullText):
    /// a generated <c>tsvector</c> column and GIN index on <c>NotebookConversationMessages</c>, standing
    /// in for the SQL Server full-text index on the same column (catalog ConversationSearch_Catalog).
    /// </summary>
    internal static readonly (string Table, string Column, string Index) ConversationMessageFullTextObjects =
        ("NotebookConversationMessages", "ContentTsv", "IX_NotebookConversationMessages_ContentTsv");

    private static SchemaSnapshot _sqlServer = null!;
    private static SchemaSnapshot _postgres = null!;
    private static IReadOnlyList<SchemaTable> _sqlServerTables = null!;

    [ClassInitialize]
    public static async Task ReadSnapshotsAsync(TestContext _)
    {
        _sqlServer = await ReadSnapshotAsync(DatabaseProvider.SqlServer);
        _postgres = await ReadSnapshotAsync(DatabaseProvider.Postgres);
        _sqlServerTables = _sqlServer.Tables.Values.Where(t => t.Name != SqlServerBackupTable).ToList();
    }

    [TestMethod]
    public async Task Postgres_baseline_migrates_an_empty_database()
    {
        var database = $"parity_fresh_{Guid.NewGuid():N}";
        await using var context = ParityDatabases.CreateContext(
            DatabaseProvider.Postgres, ParityAssembly.Databases.PostgresConnectionStringFor(database));
        try
        {
            await context.Database.MigrateAsync();

            var applied = (await context.Database.GetAppliedMigrationsAsync()).ToList();
            applied.Should().Equal(context.Database.GetMigrations(), "every Postgres migration is applied");
            applied[0].Should().EndWith("_PostgresBaselineV1");
            (await context.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
        }
        finally
        {
            await context.Database.EnsureDeletedAsync();
        }
    }

    [TestMethod]
    public void Same_tables()
    {
        _sqlServerTables.Should().NotBeEmpty();
        _sqlServer.Tables.Should().ContainKey(SqlServerBackupTable);

        ShouldMatch(_sqlServerTables.Select(t => Name(t.Name)), _postgres.Tables.Keys, "Tables");
    }

    [TestMethod]
    public void Same_columns()
    {
        // SQL Server's rowversion columns have no Postgres user column: the xmin system column takes their place.
        var rowVersions = _sqlServerTables
            .SelectMany(t => t.Columns.Where(c => c.TypeCategory == SchemaSnapshot.RowVersionCategory).Select(c => (Table: t.Name, c.Name)))
            .ToList();
        rowVersions.Select(r => r.Table).Should().BeEquivalentTo(
            "ApplicationSettings", "JobQueue", "LocalModelOperations", "LocalModelInstallations", "ProjectScheduledJobs",
            "ServiceLocalModelInstallations");
        foreach (var (table, column) in rowVersions)
        {
            _postgres.Tables.Should().ContainKey(Name(table));
            _postgres.Tables[Name(table)].Columns.Select(c => c.Name).Should().NotContain(new[] { column, "xmin" });
        }

        // The full-text columns are Postgres-only by design (see PostgresFullTextObjects and
        // ConversationMessageFullTextObjects).
        _postgres.Tables[PostgresFullTextObjects.Table].Columns.Should().ContainSingle(c => c.Name == PostgresFullTextObjects.Column)
            .Which.TypeCategory.Should().Be("other:tsvector");
        _postgres.Tables[ConversationMessageFullTextObjects.Table].Columns.Should().ContainSingle(c => c.Name == ConversationMessageFullTextObjects.Column)
            .Which.TypeCategory.Should().Be("other:tsvector");

        ShouldMatch(
            ColumnLines(_sqlServerTables.Select(t => (t.Name, t.Columns.Where(c => c.TypeCategory != SchemaSnapshot.RowVersionCategory))), nullability: true),
            ColumnLines(_postgres.Tables.Values.Select(t => (t.Name, t.Columns.Where(c =>
                (t.Name, c.Name) != (PostgresFullTextObjects.Table, PostgresFullTextObjects.Column)
                && (t.Name, c.Name) != (ConversationMessageFullTextObjects.Table, ConversationMessageFullTextObjects.Column)))), nullability: true),
            "Columns");
    }

    [TestMethod]
    public void Same_indexes()
    {
        static IEnumerable<string> Lines(IEnumerable<SchemaTable> tables, Func<SchemaTable, SchemaIndex, bool> hasFilter)
            => tables.SelectMany(t => t.Indexes.Select(i =>
                $"{Name(t.Name)}.{Name(i.Name)}: ({string.Join(", ", i.Columns.Select(Name))})"
                + (i.IncludedColumns.Count > 0 ? $" INCLUDE ({string.Join(", ", i.IncludedColumns.Select(Name))})" : "")
                + (i.IsUnique ? " unique" : "")
                + (hasFilter(t, i) ? " filtered" : "")));

        var sqlServerIndexes = _sqlServerTables.SelectMany(t => t.Indexes).ToList();
        sqlServerIndexes.Should().Contain(i => i.HasFilter);
        sqlServerIndexes.Count(i => i.IncludedColumns.Count > 0).Should().Be(8, "the model declares 8 covering indexes");

        var noOpTable = _sqlServer.Tables[NoOpSqlServerFilter.Table];
        noOpTable.Indexes.Single(i => i.Name == NoOpSqlServerFilter.Index).HasFilter.Should().BeTrue();
        noOpTable.Columns.Single(c => c.Name == NoOpSqlServerFilter.Column).IsNullable.Should().BeFalse();

        // The full-text indexes are Postgres-only by design (see PostgresFullTextObjects and
        // ConversationMessageFullTextObjects).
        _postgres.Tables[PostgresFullTextObjects.Table].Indexes.Should().ContainSingle(i => i.Name == PostgresFullTextObjects.Index)
            .Which.Columns.Should().Equal(PostgresFullTextObjects.Column);
        _postgres.Tables[ConversationMessageFullTextObjects.Table].Indexes.Should().ContainSingle(i => i.Name == ConversationMessageFullTextObjects.Index)
            .Which.Columns.Should().Equal(ConversationMessageFullTextObjects.Column);
        var postgresTables = _postgres.Tables.Values.Select(t => t with
        {
            Indexes = t.Indexes.Where(i =>
                (t.Name, i.Name) != (PostgresFullTextObjects.Table, PostgresFullTextObjects.Index)
                && (t.Name, i.Name) != (ConversationMessageFullTextObjects.Table, ConversationMessageFullTextObjects.Index)).ToList(),
        });

        ShouldMatch(
            Lines(_sqlServerTables, (t, i) => i.HasFilter && (t.Name, i.Name) != (NoOpSqlServerFilter.Table, NoOpSqlServerFilter.Index)),
            Lines(postgresTables, (_, i) => i.HasFilter),
            "Indexes");
    }

    /// <summary>
    /// SQL Server indexes <c>DocumentChunks.Content</c> in a full-text catalog; Postgres in a generated <c>tsvector</c>
    /// column with a GIN index, parsed with the GuideAnts configuration after the C#/F#/C++/.NET normalization.
    /// The search behavior on top of them is covered by <c>HybridSearchBehaviorTests</c> (integration suite).
    /// </summary>
    [TestMethod]
    public async Task Postgres_full_text_column_stands_in_for_the_sql_server_full_text_index()
    {
        await using (var sqlServer = ParityAssembly.Databases.CreateContext(DatabaseProvider.SqlServer))
        {
            var sqlServerFullText = await sqlServer.Database.SqlQueryRaw<string>("""
                SELECT CONCAT(OBJECT_NAME(fi.object_id), '(', c.name, ') KEY ', i.name, ' ON ', fc.name) AS Value
                FROM sys.fulltext_indexes fi
                JOIN sys.fulltext_index_columns fic ON fic.object_id = fi.object_id
                JOIN sys.columns c ON c.object_id = fic.object_id AND c.column_id = fic.column_id
                JOIN sys.indexes i ON i.object_id = fi.object_id AND i.index_id = fi.unique_index_id
                JOIN sys.fulltext_catalogs fc ON fc.fulltext_catalog_id = fi.fulltext_catalog_id
                """).ToListAsync();
            sqlServerFullText.Should().Equal(
                "DocumentChunks(Content) KEY PK_DocumentChunks ON DocumentChunks_Catalog",
                "NotebookConversationMessages(Content) KEY PK_NotebookConversationMessages ON ConversationSearch_Catalog");
        }

        await using var postgres = ParityAssembly.Databases.CreateContext(DatabaseProvider.Postgres);
        var column = await postgres.Database.SqlQueryRaw<string>("""
            SELECT a.attgenerated::text || ' ' || pg_get_expr(d.adbin, d.adrelid) AS "Value"
            FROM pg_attribute a
            JOIN pg_attrdef d ON d.adrelid = a.attrelid AND d.adnum = a.attnum
            WHERE a.attrelid = '"DocumentChunks"'::regclass AND a.attname = 'ContentTsv'
            """).ToListAsync();
        column.Should().Equal(
            $"s to_tsvector('{PostgresFullText.Config}'::regconfig, "
            + $"{PostgresFullText.NormalizeFunction}(\"Content\"))");

        var index = await postgres.Database.SqlQueryRaw<string>("""
            SELECT pg_get_indexdef('"IX_DocumentChunks_ContentTsv"'::regclass) AS "Value"
            """).ToListAsync();
        index.Should().Equal("""CREATE INDEX "IX_DocumentChunks_ContentTsv" ON public."DocumentChunks" USING gin ("ContentTsv")""");

        // IMMUTABLE is what lets the function feed a generated column.
        var function = await postgres.Database.SqlQueryRaw<string>("""
            SELECT p.provolatile::text || ' ' || p.proisstrict::text AS "Value"
            FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
            WHERE n.nspname = 'public' AND p.proname = 'guideants_fts_normalize'
            """).ToListAsync();
        function.Should().Equal("i true");
    }

    /// <summary>Down removes everything Up created, and Up then applies again on the same database.</summary>
    [TestMethod]
    public async Task Postgres_full_text_migration_rolls_back_and_reapplies()
    {
        var database = $"parity_fts_{Guid.NewGuid():N}";
        await using var context = ParityDatabases.CreateContext(
            DatabaseProvider.Postgres, ParityAssembly.Databases.PostgresConnectionStringFor(database));
        try
        {
            await context.Database.MigrateAsync();
            (await FullTextObjectsAsync()).Should().Equal("column", "column", "config", "dictionary", "function", "index", "index");

            var baseline = context.Database.GetMigrations().First();
            await context.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>().MigrateAsync(baseline);
            (await FullTextObjectsAsync()).Should().BeEmpty();

            await context.Database.MigrateAsync();
            (await FullTextObjectsAsync()).Should().Equal("column", "column", "config", "dictionary", "function", "index", "index");
        }
        finally
        {
            await context.Database.EnsureDeletedAsync();
        }

        Task<List<string>> FullTextObjectsAsync() => context.Database.SqlQueryRaw<string>("""
            SELECT kind AS "Value" FROM (
                SELECT 'column' AS kind FROM pg_attribute WHERE attrelid = '"DocumentChunks"'::regclass AND attname = 'ContentTsv' AND NOT attisdropped
                UNION ALL SELECT 'column' AS kind FROM pg_attribute WHERE attrelid = '"NotebookConversationMessages"'::regclass AND attname = 'ContentTsv' AND NOT attisdropped
                UNION ALL SELECT 'index' FROM pg_class WHERE relname = 'IX_DocumentChunks_ContentTsv'
                UNION ALL SELECT 'index' FROM pg_class WHERE relname = 'IX_NotebookConversationMessages_ContentTsv'
                UNION ALL SELECT 'function' FROM pg_proc WHERE proname = 'guideants_fts_normalize'
                UNION ALL SELECT 'config' FROM pg_ts_config WHERE cfgname = 'guideants_english_nostem'
                UNION ALL SELECT 'dictionary' FROM pg_ts_dict WHERE dictname = 'guideants_simple_english'
            ) objects ORDER BY kind
            """).ToListAsync();
    }

    /// <summary>
    /// Deferrability is left out of the comparison: SQL Server has no deferrable constraints, and the Postgres
    /// foreign keys that are deferred to match SQL Server's check timing are pinned by
    /// <see cref="Postgres_defers_exactly_the_no_action_checks_a_cascade_of_the_same_delete_could_outrun"/>.
    /// </summary>
    [TestMethod]
    public void Same_foreign_keys()
    {
        static IEnumerable<string> Lines(SchemaSnapshot snapshot) => snapshot.ForeignKeys.Select(f =>
            $"{Name(f.Table)}.{Name(f.Name)}: ({string.Join(", ", f.Columns.Select(Name))}) -> "
            + $"{Name(f.PrincipalTable)} ({string.Join(", ", f.PrincipalColumns.Select(Name))}) ON DELETE {f.DeleteRule}");

        _sqlServer.ForeignKeys.Should().NotBeEmpty();

        ShouldMatch(Lines(_sqlServer), Lines(_postgres), "Foreign keys");
    }

    /// <summary>
    /// SQL Server checks a NO ACTION foreign key after every cascade of the DELETE. Postgres checks it in an AFTER
    /// trigger, which can run before a cascade of the same statement has removed the referencing rows:
    /// <list type="bullet">
    /// <item>The trigger events fire in queue order: row by row, and within one row in trigger-name order. The names
    /// embed OIDs, so their order depends on creation order and on the OID counter.</item>
    /// <item>The events that a cascade queues fire after the events already queued, one cascade level at a time.</item>
    /// </list>
    /// So when a root delete reaches the referenced table at cascade depth p and the referencing table at depth d, the
    /// check fires after the referencing rows are gone if d &lt;= p, and before them if d &gt; p + 1. If d = p + 1, the
    /// check and the cascade are in the same pass and race in queue order: by trigger name when they belong to the same
    /// row (UserRoles), by row order when they belong to two different rows (a guide and its crew member deleted together). The foreign keys with d &gt; p for some root are DEFERRABLE INITIALLY DEFERRED on
    /// Postgres (the Postgres baseline migration does this): a deferred NO ACTION check runs at commit, after every
    /// cascade, since Postgres never defers referential actions. Every other foreign key stays NOT DEFERRABLE, so its
    /// check keeps SQL Server's statement-time timing. SQL Server forbids multiple cascade paths, so a table has at most
    /// one depth below a root.
    /// </summary>
    [TestMethod]
    public void Postgres_defers_exactly_the_no_action_checks_a_cascade_of_the_same_delete_could_outrun()
    {
        const string NotDeferrable = "NOT DEFERRABLE";
        static string Key(string table, string foreignKey) => $"{Name(table)}.{Name(foreignKey)}";

        var cascadeChildren = _sqlServer.ForeignKeys
            .Where(f => f.DeleteRule == "CASCADE")
            .ToLookup(f => f.PrincipalTable, f => f.Table, StringComparer.Ordinal);

        Dictionary<string, int> CascadeDepths(string root)
        {
            var depths = new Dictionary<string, int>(StringComparer.Ordinal) { [root] = 0 };
            var queue = new Queue<string>([root]);
            while (queue.TryDequeue(out var table))
            {
                foreach (var child in cascadeChildren[table])
                {
                    depths.TryAdd(child, depths[table] + 1).Should().BeTrue($"SQL Server allows one cascade path from {root} to {child}");
                    queue.Enqueue(child);
                }
            }
            return depths;
        }

        var depthsByRoot = _sqlServerTables.Select(t => CascadeDepths(t.Name)).ToList();
        var mustDefer = new List<string>();
        var alreadyOrdered = new List<string>();
        foreach (var foreignKey in _sqlServer.ForeignKeys.Where(f => f.DeleteRule == "NO ACTION"))
        {
            var shadows = depthsByRoot
                .Where(d => d.ContainsKey(foreignKey.PrincipalTable) && d.GetValueOrDefault(foreignKey.Table) > 0)
                .Select(d => (Referenced: d[foreignKey.PrincipalTable], Referencing: d[foreignKey.Table]))
                .ToList();

            if (shadows.Any(s => s.Referencing > s.Referenced))
            {
                mustDefer.Add(Key(foreignKey.Table, foreignKey.Name));
            }
            else if (shadows.Count > 0)
            {
                alreadyOrdered.Add(Key(foreignKey.Table, foreignKey.Name));
            }
        }

        // Pinned so that a model change that adds or removes such a shape is reviewed (parity report #19, #23 to #25).
        mustDefer.Should().BeEquivalentTo(
            Key("GuideMembers", "FK_GuideMembers_Assistants_AssistantId"),
            Key("MessageAttachments", "FK_MessageAttachments_NotebookFiles_NotebookFileId"),
            Key("UserRoles", "FK_UserRoles_Users_AssignedByUserId"),
            Key("ProjectUserRoles", "FK_ProjectUserRoles_Users_AssignedByUserId"));
        alreadyOrdered.Should().BeEquivalentTo(
            Key("AgentInvocations", "FK_AgentInvocations_AgentInvocations_ParentInvocationId"),
            Key("ContentFileVersions", "FK_ContentFileVersions_ContentFileVersions_OriginVersionId"),
            Key("NotebookConversationMessages", "FK_NotebookConversationMessages_ConversationTurns_NotebookConversationId_TurnIndex"));

        _sqlServer.ForeignKeys.Should().OnlyContain(f => f.Deferrability == NotDeferrable);
        ShouldMatch(
            mustDefer.Select(k => $"{k}: DEFERRABLE INITIALLY DEFERRED"),
            _postgres.ForeignKeys.Where(f => f.Deferrability != NotDeferrable).Select(f => $"{Key(f.Table, f.Name)}: {f.Deferrability}"),
            "Deferred foreign keys");
    }

    [TestMethod]
    public void Same_views()
    {
        // The model maps ConversationCurrentState to a view that the migrations create with raw SQL.
        _sqlServer.Views.Should().ContainKey("ConversationCurrentState");

        // View columns are compared without nullability: Postgres reports every view column as nullable.
        ShouldMatch(
            ColumnLines(_sqlServer.Views.Values.Select(v => (v.Name, v.Columns.AsEnumerable())), nullability: false),
            ColumnLines(_postgres.Views.Values.Select(v => (v.Name, v.Columns.AsEnumerable())), nullability: false),
            "Views");
    }

    private static async Task<SchemaSnapshot> ReadSnapshotAsync(DatabaseProvider provider)
    {
        await using var context = ParityAssembly.Databases.CreateContext(provider);
        var connection = context.Database.GetDbConnection();
        try
        {
            return await SchemaSnapshot.ReadAsync(connection, provider);
        }
        finally
        {
            await connection.CloseAsync();
        }
    }

    private static IEnumerable<string> ColumnLines(
        IEnumerable<(string Relation, IEnumerable<SchemaColumn> Columns)> relations, bool nullability)
        => relations.SelectMany(r => r.Columns.Select(c =>
            $"{Name(r.Relation)}.{Name(c.Name)}: {c.TypeCategory}" + (nullability ? (c.IsNullable ? " null" : " not null") : "")));

    /// <summary>The Postgres name for an identifier; names that already fit (all Postgres ones) are unchanged.</summary>
    private static string Name(string identifier) => PostgresModelAdapter.ShortenIdentifier(identifier);

    /// <summary>Fails with every line that only one provider has, so a single run lists all differences.</summary>
    private static void ShouldMatch(IEnumerable<string> sqlServer, IEnumerable<string> postgres, string what)
    {
        var sqlServerLines = sqlServer.ToHashSet(StringComparer.Ordinal);
        var postgresLines = postgres.ToHashSet(StringComparer.Ordinal);
        var sqlServerOnly = sqlServerLines.Except(postgresLines).Order(StringComparer.Ordinal).ToList();
        var postgresOnly = postgresLines.Except(sqlServerLines).Order(StringComparer.Ordinal).ToList();

        if (sqlServerOnly.Count == 0 && postgresOnly.Count == 0)
        {
            return;
        }

        Assert.Fail(
            $"{what} differ.{Environment.NewLine}"
            + $"SQL Server only ({sqlServerOnly.Count}):{Environment.NewLine}  {string.Join(Environment.NewLine + "  ", sqlServerOnly)}{Environment.NewLine}"
            + $"Postgres only ({postgresOnly.Count}):{Environment.NewLine}  {string.Join(Environment.NewLine + "  ", postgresOnly)}");
    }
}
