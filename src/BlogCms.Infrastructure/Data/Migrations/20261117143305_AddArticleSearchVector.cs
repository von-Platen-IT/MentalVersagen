using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlogCms.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddArticleSearchVector : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Generierte tsvector-Spalte für die deutsche Volltextsuche.
            // EF Core kann generierte Spalten nicht selbst scaffolden, daher Raw-SQL.
            migrationBuilder.Sql(
                """
                ALTER TABLE "Articles" ADD COLUMN "SearchVector" tsvector
                  GENERATED ALWAYS AS (
                    to_tsvector('german'::regconfig,
                      coalesce("Title", '') || ' ' ||
                      coalesce("Excerpt", '') || ' ' ||
                      coalesce("ContentMarkdown", ''))
                  ) STORED;
                """);

            migrationBuilder.Sql(
                """
                CREATE INDEX "IX_Articles_SearchVector"
                  ON "Articles" USING GIN ("SearchVector");
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX IF EXISTS \"IX_Articles_SearchVector\";");
            migrationBuilder.Sql("ALTER TABLE \"Articles\" DROP COLUMN IF EXISTS \"SearchVector\";");
        }
    }
}
