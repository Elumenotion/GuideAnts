using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GuideAntsApi.DataModel.Postgres.Migrations
{
    /// <summary>
    /// Full-text search over <see cref="GuideAntsApi.DataModel.Models.NotebookConversationMessage.Content"/>,
    /// the Postgres counterpart of the SQL Server full-text index created by the same-named migration
    /// (SearchConversationsAsync queries it). The model doesn't change: the generated
    /// <c>ContentTsv</c> column is not mapped, and EF never reads or writes it.
    /// </summary>
    /// <remarks>
    /// The text search configuration (<c>guideants_english_nostem</c>) and the normalization function
    /// (<c>guideants_fts_normalize</c>) already exist (migration AddDocumentChunkFullText); this
    /// migration only adds the column and its GIN index. The names are the constants of
    /// <c>PostgresFullText</c> (GuideAntsApi.BackgroundJobs), spelled out here so this migration never changes.
    /// </remarks>
    public partial class AddConversationMessageFullText : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                ALTER TABLE "NotebookConversationMessages" ADD COLUMN "ContentTsv" tsvector
                    GENERATED ALWAYS AS (to_tsvector('guideants_english_nostem'::regconfig, guideants_fts_normalize("Content"))) STORED;
                """);
            migrationBuilder.Sql(
                """CREATE INDEX "IX_NotebookConversationMessages_ContentTsv" ON "NotebookConversationMessages" USING GIN ("ContentTsv");""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """DROP INDEX IF EXISTS "IX_NotebookConversationMessages_ContentTsv";""");
            migrationBuilder.Sql(
                """ALTER TABLE "NotebookConversationMessages" DROP COLUMN IF EXISTS "ContentTsv";""");
        }
    }
}
