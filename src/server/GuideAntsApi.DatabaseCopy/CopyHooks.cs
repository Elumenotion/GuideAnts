using Npgsql;

namespace GuideAntsApi.DatabaseCopy;

/// <summary>Test seams. Each hook runs inside the copy's Postgres transaction.</summary>
public sealed class CopyHooks
{
    public static CopyHooks None { get; } = new();

    /// <summary>After the target's tables were emptied, before the first table is copied.</summary>
    public Func<NpgsqlConnection, CancellationToken, Task>? AfterWipe { get; init; }

    /// <summary>After every table was copied and the deferred columns filled in, before verification.</summary>
    public Func<NpgsqlConnection, CancellationToken, Task>? BeforeVerify { get; init; }
}
