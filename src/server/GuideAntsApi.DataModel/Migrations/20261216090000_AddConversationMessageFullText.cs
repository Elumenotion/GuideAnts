using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GuideAntsApi.DataModel.Migrations
{
    /// <summary>
    /// Full-text index over <see cref="GuideAntsApi.DataModel.Models.NotebookConversationMessage.Content"/>
    /// for the scoped conversation search (SearchConversationsAsync). Mirrors the DocumentChunks
    /// pattern: a full-text catalog plus an index on the content column, created only when the
    /// instance has full-text support installed. The model does not change.
    /// </summary>
    public partial class AddConversationMessageFullText : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                @"
                IF NOT EXISTS (SELECT * FROM sys.fulltext_catalogs WHERE name = 'ConversationSearch_Catalog')
                    IF FULLTEXTSERVICEPROPERTY('IsFullTextInstalled') = 1
                    BEGIN
                        CREATE FULLTEXT CATALOG ConversationSearch_Catalog;
                    END
                ",
                suppressTransaction: true);

            migrationBuilder.Sql(
                @"
                IF FULLTEXTSERVICEPROPERTY('IsFullTextInstalled') = 1 AND NOT EXISTS (SELECT * FROM sys.fulltext_indexes WHERE object_id = OBJECT_ID('NotebookConversationMessages'))
                BEGIN
                    CREATE FULLTEXT INDEX ON NotebookConversationMessages(Content)
                    KEY INDEX PK_NotebookConversationMessages
                    ON ConversationSearch_Catalog;
                END
                ",
                suppressTransaction: true);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                @"
                IF FULLTEXTSERVICEPROPERTY('IsFullTextInstalled') = 1 AND EXISTS (SELECT * FROM sys.fulltext_indexes WHERE object_id = OBJECT_ID('NotebookConversationMessages'))
                BEGIN
                    DROP FULLTEXT INDEX ON NotebookConversationMessages;
                END
                ",
                suppressTransaction: true);

            migrationBuilder.Sql(
                @"
                IF FULLTEXTSERVICEPROPERTY('IsFullTextInstalled') = 1 AND EXISTS (SELECT * FROM sys.fulltext_catalogs WHERE name = 'ConversationSearch_Catalog')
                AND NOT EXISTS (
                    SELECT * FROM sys.fulltext_indexes WHERE fulltext_catalog_id = (
                        SELECT fulltext_catalog_id FROM sys.fulltext_catalogs WHERE name = 'ConversationSearch_Catalog'
                    )
                )
                    DROP FULLTEXT CATALOG ConversationSearch_Catalog;
                ",
                suppressTransaction: true);
        }
    }
}
