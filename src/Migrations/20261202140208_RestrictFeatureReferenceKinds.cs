using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AITSYS.Discord.LibraryDevelopmentTracking.Migrations;

/// <inheritdoc />
public partial class _20261202140208_RestrictFeatureReferenceKinds : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DELETE FROM "FeatureReferences" AS duplicate
            USING (
                SELECT "Id", ROW_NUMBER() OVER (PARTITION BY "FeatureId", "Kind" ORDER BY "SortOrder", "Id") AS row_number
                FROM "FeatureReferences"
            ) AS ranked
            WHERE duplicate."Id" = ranked."Id" AND ranked.row_number > 1;
            """);

        migrationBuilder.DropIndex(
            name: "IX_FeatureReferences_FeatureId_SortOrder",
            table: "FeatureReferences");

        migrationBuilder.CreateIndex(
            name: "IX_FeatureReferences_FeatureId_Kind",
            table: "FeatureReferences",
            columns: new[] { "FeatureId", "Kind" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_FeatureReferences_FeatureId_Kind",
            table: "FeatureReferences");

        migrationBuilder.CreateIndex(
            name: "IX_FeatureReferences_FeatureId_SortOrder",
            table: "FeatureReferences",
            columns: new[] { "FeatureId", "SortOrder" });
    }
}
