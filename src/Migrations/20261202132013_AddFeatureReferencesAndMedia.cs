using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AITSYS.Discord.LibraryDevelopmentTracking.Migrations;

/// <inheritdoc />
public partial class _20261202132013_AddFeatureReferencesAndMedia : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "FeatureMedia",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                FeatureId = table.Column<Guid>(type: "uuid", nullable: false),
                StorageKey = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                ContentType = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                Description = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                SortOrder = table.Column<int>(type: "integer", nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_FeatureMedia", x => x.Id);
                table.ForeignKey(
                    name: "FK_FeatureMedia_Features_FeatureId",
                    column: x => x.FeatureId,
                    principalTable: "Features",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "FeatureReferences",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                FeatureId = table.Column<Guid>(type: "uuid", nullable: false),
                Kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                Url = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                SortOrder = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_FeatureReferences", x => x.Id);
                table.ForeignKey(
                    name: "FK_FeatureReferences_Features_FeatureId",
                    column: x => x.FeatureId,
                    principalTable: "Features",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_FeatureMedia_FeatureId_SortOrder",
            table: "FeatureMedia",
            columns: new[] { "FeatureId", "SortOrder" });

        migrationBuilder.CreateIndex(
            name: "IX_FeatureReferences_FeatureId_SortOrder",
            table: "FeatureReferences",
            columns: new[] { "FeatureId", "SortOrder" });

        migrationBuilder.Sql("""
            CREATE VIEW public_feature_references WITH (security_barrier = true) AS
            SELECT feature."Key" AS "FeatureKey", reference."Kind" AS "Kind", reference."Url" AS "Url", reference."SortOrder" AS "SortOrder"
            FROM public."FeatureReferences" AS reference
            INNER JOIN public."Features" AS feature ON feature."Id" = reference."FeatureId"
            WHERE feature."IsActive" AND feature."IsPublic";

            CREATE VIEW public_feature_media WITH (security_barrier = true) AS
            SELECT feature."Key" AS "FeatureKey", media."Id" AS "MediaId", media."StorageKey" AS "StorageKey",
                media."ContentType" AS "ContentType", media."Description" AS "Description", media."SortOrder" AS "SortOrder"
            FROM public."FeatureMedia" AS media
            INNER JOIN public."Features" AS feature ON feature."Id" = media."FeatureId"
            WHERE feature."IsActive" AND feature."IsPublic";

            GRANT SELECT ON public_feature_references, public_feature_media TO tracker_public;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP VIEW IF EXISTS public_feature_media; DROP VIEW IF EXISTS public_feature_references;");
        migrationBuilder.DropTable(
            name: "FeatureMedia");

        migrationBuilder.DropTable(
            name: "FeatureReferences");
    }
}
