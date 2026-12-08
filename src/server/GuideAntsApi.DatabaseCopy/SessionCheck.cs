using Microsoft.Data.SqlClient;
using Npgsql;

namespace GuideAntsApi.DatabaseCopy;

public sealed record ConnectedSession(string Program, string Host, string Login)
{
    public override string ToString() => $"{Program} on {Host} as {Login}";
}

/// <summary>Finds other programs connected to a database. Both checks exclude the command's own session.</summary>
public static class SessionCheck
{
    /// <summary>Runs on the first connection the command opens to the database.</summary>
    public static async Task<(IReadOnlyList<ConnectedSession> Others, bool CanSeeOthers)> SqlServerAsync(
        string connectionString, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        return await SqlServerAsync(connection, cancellationToken);
    }

    public static async Task<(IReadOnlyList<ConnectedSession> Others, bool CanSeeOthers)> SqlServerAsync(
        SqlConnection connection, CancellationToken cancellationToken)
    {
        await using var permission = new SqlCommand("SELECT CAST(HAS_PERMS_BY_NAME(NULL, NULL, 'VIEW SERVER STATE') AS int)", connection);
        var canSee = Convert.ToInt32(await permission.ExecuteScalarAsync(cancellationToken)) == 1;

        await using var command = new SqlCommand(
            """
            SELECT ISNULL(program_name, ''), ISNULL(host_name, ''), ISNULL(login_name, '')
            FROM sys.dm_exec_sessions
            WHERE is_user_process = 1 AND database_id = DB_ID() AND session_id <> @@SPID
            ORDER BY session_id
            """, connection);
        var sessions = new List<ConnectedSession>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            sessions.Add(Describe(reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        }

        return (sessions, canSee);
    }

    /// <summary>Connect to the maintenance database, so the check works before the target exists and never opens it.</summary>
    public static async Task<IReadOnlyList<ConnectedSession>> PostgresAsync(
        NpgsqlConnection maintenanceConnection, string database, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT coalesce(application_name, ''), coalesce(client_addr::text, 'local'), coalesce(usename, '')
            FROM pg_stat_activity
            WHERE datname = @db AND backend_type = 'client backend' AND pid <> pg_backend_pid()
            ORDER BY pid
            """, maintenanceConnection);
        command.Parameters.AddWithValue("db", database);
        var sessions = new List<ConnectedSession>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            sessions.Add(Describe(reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        }

        return sessions;
    }

    private static ConnectedSession Describe(string program, string host, string login)
        => new(string.IsNullOrWhiteSpace(program) ? "(unknown program)" : program,
            string.IsNullOrWhiteSpace(host) ? "(unknown host)" : host,
            login);
}
