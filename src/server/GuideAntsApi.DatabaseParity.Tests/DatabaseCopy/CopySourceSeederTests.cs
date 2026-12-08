using FluentAssertions;
using GuideAntsApi.DatabaseCopy;
using Microsoft.Data.SqlClient;

namespace GuideAntsApi.DatabaseParity.Tests.DatabaseCopy;

[TestClass]
public sealed class CopySourceSeederTests
{
    private static async Task<T> ScalarAsync<T>(string sql)
    {
        await CopySource.EnsureAsync();
        await using var connection = new SqlConnection(CopySource.ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync())!;
    }

    [TestMethod]
    public async Task Every_table_in_the_model_has_a_values_row_and_a_nulls_row()
    {
        var seed = await CopySource.EnsureAsync();
        foreach (var table in CopySource.Plan.Tables)
        {
            seed.ValuesRowKeys.Should().ContainKey(table.SqlServerName);
            seed.NullsRowKeys.Should().ContainKey(table.SqlServerName);
            var count = await ScalarAsync<int>($"SELECT COUNT(*) FROM [{table.SqlServerSchema}].[{table.SqlServerName}]");
            count.Should().BeGreaterThanOrEqualTo(2, table.SqlServerName);
        }
    }

    [TestMethod]
    public async Task The_edge_values_are_stored_as_written()
    {
        (await ScalarAsync<int>("SELECT TOP 1 UNICODE(SUBSTRING([Title], 6, 1)) FROM [NotebookConversations] WHERE [Title] LIKE 'Trip%'")).Should().Be(0xD83D);
        (await ScalarAsync<string>("SELECT TOP 1 [Content] FROM [NotebookConversationMessages] WHERE [Content] LIKE 'before%'")).Should().Contain("\0");
        (await ScalarAsync<bool>("SELECT TOP 1 [ShowSpeechToText] FROM [PublishedGuides] ORDER BY [ShowSpeechToText]")).Should().BeFalse();
        var created = await ScalarAsync<DateTime>("SELECT MAX([Created]) FROM [Projects] WHERE [Created] = '2026-03-04T05:06:07.1234567'");
        (created.Ticks % 10).Should().Be(7);
        (await ScalarAsync<int>("SELECT COUNT(*) FROM [DocumentChunks]")).Should().BeGreaterThanOrEqualTo(CopySourceSeeder.ExtraDocumentChunks);
    }
}
