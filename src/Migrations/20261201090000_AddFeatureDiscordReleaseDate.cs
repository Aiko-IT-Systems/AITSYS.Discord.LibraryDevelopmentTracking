// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using AITSYS.Discord.LibraryDevelopmentTracking.Data;

using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AITSYS.Discord.LibraryDevelopmentTracking.Migrations;

/// <inheritdoc />
[DbContext(typeof(TrackerDbContext))]
[Migration("20261201090000_AddFeatureDiscordReleaseDate")]
public partial class AddFeatureDiscordReleaseDate : Migration
{
	/// <inheritdoc />
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.AddColumn<DateOnly>(
			name: "DiscordReleaseDate",
			table: "Features",
			type: "date",
			nullable: true);

		migrationBuilder.Sql("""
			CREATE OR REPLACE VIEW public.public_feature_catalog WITH (security_barrier = true) AS
			SELECT
				feature."Id" AS "FeatureId",
				feature."Key" AS "FeatureKey",
				feature."Title" AS "Title",
				feature."Description" AS "Description",
				feature."Category" AS "Category",
				library."Key" AS "LibraryKey",
				library."Name" AS "LibraryName",
				library."Language" AS "Language",
				implementation."Status" AS "Status",
				release."Version" AS "Version",
				library."RepositoryUrl" AS "RepositoryUrl",
				pull_requests."PullRequestLinks" AS "PullRequestLinks",
				CASE
					WHEN implementation."ReferenceUrl" ~* '^https://github\.com/[^/]+/[^/]+/commit/[0-9a-f]{7,40}/?$'
						THEN implementation."ReferenceUrl"
					ELSE NULL
				END AS "CommitUrl",
				COALESCE(feature."DiscordReleaseDate", (feature."CreatedAt" AT TIME ZONE 'UTC')::date) AS "DiscordReleaseDate"
			FROM public."Features" AS feature
			LEFT JOIN public."Implementations" AS implementation ON implementation."FeatureId" = feature."Id"
			LEFT JOIN public."Libraries" AS library ON library."Id" = implementation."LibraryId" AND library."IsActive"
			LEFT JOIN LATERAL (
				SELECT tracked_release."Version"
				FROM public."Releases" AS tracked_release
				WHERE tracked_release."ImplementationId" = implementation."Id"
				ORDER BY tracked_release."ReleasedAt" DESC
				LIMIT 1
			) AS release ON true
			LEFT JOIN LATERAL (
				SELECT COALESCE(
					jsonb_agg(
						jsonb_build_object('url', tracked_pull_request."Url", 'number', tracked_pull_request."Number")
						ORDER BY tracked_pull_request."CreatedAt" DESC
					),
					'[]'::jsonb
				) AS "PullRequestLinks"
				FROM public."PullRequests" AS tracked_pull_request
				WHERE tracked_pull_request."ImplementationId" = implementation."Id"
			) AS pull_requests ON true
			WHERE feature."IsActive" AND feature."IsPublic";
			""");
	}

	/// <inheritdoc />
	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.Sql("""
			DROP VIEW public.public_feature_catalog;
			CREATE VIEW public.public_feature_catalog WITH (security_barrier = true) AS
			SELECT
				feature."Id" AS "FeatureId",
				feature."Key" AS "FeatureKey",
				feature."Title" AS "Title",
				feature."Description" AS "Description",
				feature."Category" AS "Category",
				library."Key" AS "LibraryKey",
				library."Name" AS "LibraryName",
				library."Language" AS "Language",
				implementation."Status" AS "Status",
				release."Version" AS "Version",
				library."RepositoryUrl" AS "RepositoryUrl",
				pull_requests."PullRequestLinks" AS "PullRequestLinks",
				CASE
					WHEN implementation."ReferenceUrl" ~* '^https://github\.com/[^/]+/[^/]+/commit/[0-9a-f]{7,40}/?$'
						THEN implementation."ReferenceUrl"
					ELSE NULL
				END AS "CommitUrl"
			FROM public."Features" AS feature
			LEFT JOIN public."Implementations" AS implementation ON implementation."FeatureId" = feature."Id"
			LEFT JOIN public."Libraries" AS library ON library."Id" = implementation."LibraryId" AND library."IsActive"
			LEFT JOIN LATERAL (
				SELECT tracked_release."Version"
				FROM public."Releases" AS tracked_release
				WHERE tracked_release."ImplementationId" = implementation."Id"
				ORDER BY tracked_release."ReleasedAt" DESC
				LIMIT 1
			) AS release ON true
			LEFT JOIN LATERAL (
				SELECT COALESCE(
					jsonb_agg(
						jsonb_build_object('url', tracked_pull_request."Url", 'number', tracked_pull_request."Number")
						ORDER BY tracked_pull_request."CreatedAt" DESC
					),
					'[]'::jsonb
				) AS "PullRequestLinks"
				FROM public."PullRequests" AS tracked_pull_request
				WHERE tracked_pull_request."ImplementationId" = implementation."Id"
			) AS pull_requests ON true
			WHERE feature."IsActive" AND feature."IsPublic";

			GRANT SELECT ON public.public_feature_catalog TO tracker_public;
			""");

		migrationBuilder.DropColumn(name: "DiscordReleaseDate", table: "Features");
	}
}
