// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AITSYS.Discord.LibraryDevelopmentTracking.Migrations;

/// <inheritdoc />
public partial class _20261202181456_AddPublicFeatureMediaVisibility : Migration
{
	/// <inheritdoc />
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.AddColumn<bool>(
			name: "IsPublic",
			table: "FeatureMedia",
			type: "boolean",
			nullable: false,
			defaultValue: false);

		migrationBuilder.Sql("""
            DROP VIEW IF EXISTS public_feature_media;
            CREATE VIEW public_feature_media WITH (security_barrier = true) AS
            SELECT feature."Key" AS "FeatureKey", media."Id" AS "MediaId", media."StorageKey" AS "StorageKey",
                media."ContentType" AS "ContentType", media."Description" AS "Description", media."SortOrder" AS "SortOrder"
            FROM public."FeatureMedia" AS media
            INNER JOIN public."Features" AS feature ON feature."Id" = media."FeatureId"
            WHERE feature."IsActive" AND feature."IsPublic" AND media."IsPublic";

            GRANT SELECT ON public_feature_media TO tracker_public;
            """);
	}

	/// <inheritdoc />
	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.Sql("""
            DROP VIEW IF EXISTS public_feature_media;
            CREATE VIEW public_feature_media WITH (security_barrier = true) AS
            SELECT feature."Key" AS "FeatureKey", media."Id" AS "MediaId", media."StorageKey" AS "StorageKey",
                media."ContentType" AS "ContentType", media."Description" AS "Description", media."SortOrder" AS "SortOrder"
            FROM public."FeatureMedia" AS media
            INNER JOIN public."Features" AS feature ON feature."Id" = media."FeatureId"
            WHERE feature."IsActive" AND feature."IsPublic";

            GRANT SELECT ON public_feature_media TO tracker_public;
            """);

		migrationBuilder.DropColumn(
			name: "IsPublic",
			table: "FeatureMedia");
	}
}
