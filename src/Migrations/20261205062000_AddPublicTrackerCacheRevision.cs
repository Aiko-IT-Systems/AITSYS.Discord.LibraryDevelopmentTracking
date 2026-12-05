// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using AITSYS.Discord.LibraryDevelopmentTracking.Tracker;

using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Migrations;

[DbContext(typeof(TrackerDbContext))]
[Migration("20261205062000_AddPublicTrackerCacheRevision")]
public sealed class AddPublicTrackerCacheRevision : Migration
{
	protected override void Up(MigrationBuilder migrationBuilder)
		=> migrationBuilder.Sql("""
			CREATE TABLE public.public_tracker_cache_revision (
				"Singleton" boolean PRIMARY KEY DEFAULT true CHECK ("Singleton"),
				"Revision" uuid NOT NULL DEFAULT gen_random_uuid()
			);
			INSERT INTO public.public_tracker_cache_revision DEFAULT VALUES;
			GRANT SELECT ("Revision") ON public.public_tracker_cache_revision TO tracker_public;

			CREATE FUNCTION public.rotate_public_tracker_cache_revision() RETURNS trigger
			LANGUAGE plpgsql AS $$
			BEGIN
				UPDATE public.public_tracker_cache_revision SET "Revision" = gen_random_uuid();
				RETURN NULL;
			END;
			$$;

			CREATE TRIGGER public_tracker_feature_visibility
				AFTER UPDATE ON public."Features"
				FOR EACH ROW WHEN (
					(OLD."IsActive" AND OLD."IsPublic") IS DISTINCT FROM (NEW."IsActive" AND NEW."IsPublic")
					OR (OLD."IsPublic" AND OLD."IsActive" AND OLD."Key" IS DISTINCT FROM NEW."Key")
				)
				EXECUTE FUNCTION public.rotate_public_tracker_cache_revision();
			CREATE TRIGGER public_tracker_feature_membership
				AFTER INSERT OR DELETE OR TRUNCATE ON public."Features"
				FOR EACH STATEMENT EXECUTE FUNCTION public.rotate_public_tracker_cache_revision();

			CREATE TRIGGER public_tracker_media_visibility
				AFTER UPDATE ON public."FeatureMedia"
				FOR EACH ROW WHEN (
					OLD."IsPublic" IS DISTINCT FROM NEW."IsPublic"
					OR (OLD."IsPublic" AND (OLD."FeatureId" IS DISTINCT FROM NEW."FeatureId"
						OR OLD."Id" IS DISTINCT FROM NEW."Id" OR OLD."StorageKey" IS DISTINCT FROM NEW."StorageKey"))
				)
				EXECUTE FUNCTION public.rotate_public_tracker_cache_revision();
			CREATE TRIGGER public_tracker_media_membership
				AFTER INSERT OR DELETE OR TRUNCATE ON public."FeatureMedia"
				FOR EACH STATEMENT EXECUTE FUNCTION public.rotate_public_tracker_cache_revision();
			""");

	protected override void Down(MigrationBuilder migrationBuilder)
		=> migrationBuilder.Sql("""
			DROP TRIGGER public_tracker_media_membership ON public."FeatureMedia";
			DROP TRIGGER public_tracker_media_visibility ON public."FeatureMedia";
			DROP TRIGGER public_tracker_feature_membership ON public."Features";
			DROP TRIGGER public_tracker_feature_visibility ON public."Features";
			DROP FUNCTION public.rotate_public_tracker_cache_revision();
			DROP TABLE public.public_tracker_cache_revision;
			""");
}
