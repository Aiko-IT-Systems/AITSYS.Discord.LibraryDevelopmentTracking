// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using Microsoft.EntityFrameworkCore.Migrations;

using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace AITSYS.Discord.LibraryDevelopmentTracking.Migrations
{
	/// <inheritdoc />
	public partial class InitialTrackerSchema : Migration
	{
		/// <inheritdoc />
		protected override void Up(MigrationBuilder migrationBuilder)
		{
			migrationBuilder.CreateTable(
				name: "Features",
				columns: table => new
				{
					Id = table.Column<Guid>(type: "uuid", nullable: false),
					Key = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
					Title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
					Description = table.Column<string>(type: "text", nullable: true),
					Category = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
					DocumentationUrl = table.Column<string>(type: "text", nullable: true),
					ExternalReference = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
					IsPublic = table.Column<bool>(type: "boolean", nullable: false),
					SortOrder = table.Column<int>(type: "integer", nullable: false),
					IsActive = table.Column<bool>(type: "boolean", nullable: false),
					CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
					UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
				},
				constraints: table =>
				{
					table.PrimaryKey("PK_Features", x => x.Id);
				});

			migrationBuilder.CreateTable(
				name: "Libraries",
				columns: table => new
				{
					Id = table.Column<Guid>(type: "uuid", nullable: false),
					Key = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
					Name = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
					Language = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
					RepositoryUrl = table.Column<string>(type: "text", nullable: true),
					DiscordRoleId = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: true),
					SortOrder = table.Column<int>(type: "integer", nullable: false),
					IsActive = table.Column<bool>(type: "boolean", nullable: false),
					CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
					UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
				},
				constraints: table =>
				{
					table.PrimaryKey("PK_Libraries", x => x.Id);
				});

			migrationBuilder.CreateTable(
				name: "Implementations",
				columns: table => new
				{
					Id = table.Column<Guid>(type: "uuid", nullable: false),
					FeatureId = table.Column<Guid>(type: "uuid", nullable: false),
					LibraryId = table.Column<Guid>(type: "uuid", nullable: false),
					Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
					Notes = table.Column<string>(type: "text", nullable: true),
					ReferenceUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
					ManualTracking = table.Column<bool>(type: "boolean", nullable: false),
					UpdatedByDiscordUserId = table.Column<long>(type: "bigint", nullable: true),
					CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
					UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
				},
				constraints: table =>
				{
					table.PrimaryKey("PK_Implementations", x => x.Id);
					table.ForeignKey(
						name: "FK_Implementations_Features_FeatureId",
						column: x => x.FeatureId,
						principalTable: "Features",
						principalColumn: "Id",
						onDelete: ReferentialAction.Cascade);
					table.ForeignKey(
						name: "FK_Implementations_Libraries_LibraryId",
						column: x => x.LibraryId,
						principalTable: "Libraries",
						principalColumn: "Id",
						onDelete: ReferentialAction.Restrict);
				});

			migrationBuilder.CreateTable(
				name: "AuditEntries",
				columns: table => new
				{
					Id = table.Column<long>(type: "bigint", nullable: false)
						.Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
					ImplementationId = table.Column<Guid>(type: "uuid", nullable: false),
					EventType = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
					Summary = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
					PreviousValue = table.Column<string>(type: "text", nullable: true),
					NewValue = table.Column<string>(type: "text", nullable: true),
					Source = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
					ActorDiscordUserId = table.Column<long>(type: "bigint", nullable: true),
					ActorName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
					OccurredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
				},
				constraints: table =>
				{
					table.PrimaryKey("PK_AuditEntries", x => x.Id);
					table.ForeignKey(
						name: "FK_AuditEntries_Implementations_ImplementationId",
						column: x => x.ImplementationId,
						principalTable: "Implementations",
						principalColumn: "Id",
						onDelete: ReferentialAction.Cascade);
				});

			migrationBuilder.CreateTable(
				name: "PullRequests",
				columns: table => new
				{
					Id = table.Column<Guid>(type: "uuid", nullable: false),
					ImplementationId = table.Column<Guid>(type: "uuid", nullable: false),
					RepositoryOwner = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
					RepositoryName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
					Number = table.Column<int>(type: "integer", nullable: false),
					Url = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
					Title = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
					State = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
					IsDraft = table.Column<bool>(type: "boolean", nullable: false),
					LastCheckedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
					NextCheckAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
					MergedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
					ClosedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
					CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
				},
				constraints: table =>
				{
					table.PrimaryKey("PK_PullRequests", x => x.Id);
					table.ForeignKey(
						name: "FK_PullRequests_Implementations_ImplementationId",
						column: x => x.ImplementationId,
						principalTable: "Implementations",
						principalColumn: "Id",
						onDelete: ReferentialAction.Cascade);
				});

			migrationBuilder.CreateTable(
				name: "Releases",
				columns: table => new
				{
					Id = table.Column<Guid>(type: "uuid", nullable: false),
					ImplementationId = table.Column<Guid>(type: "uuid", nullable: false),
					Version = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
					ReleaseUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
					RecordedByDiscordUserId = table.Column<long>(type: "bigint", nullable: true),
					ReleasedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
				},
				constraints: table =>
				{
					table.PrimaryKey("PK_Releases", x => x.Id);
					table.ForeignKey(
						name: "FK_Releases_Implementations_ImplementationId",
						column: x => x.ImplementationId,
						principalTable: "Implementations",
						principalColumn: "Id",
						onDelete: ReferentialAction.Cascade);
				});

			migrationBuilder.CreateTable(
				name: "StatusEvents",
				columns: table => new
				{
					Id = table.Column<long>(type: "bigint", nullable: false)
						.Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
					ImplementationId = table.Column<Guid>(type: "uuid", nullable: false),
					PreviousStatus = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
					NewStatus = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
					Source = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
					ActorDiscordUserId = table.Column<long>(type: "bigint", nullable: true),
					OccurredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
				},
				constraints: table =>
				{
					table.PrimaryKey("PK_StatusEvents", x => x.Id);
					table.ForeignKey(
						name: "FK_StatusEvents_Implementations_ImplementationId",
						column: x => x.ImplementationId,
						principalTable: "Implementations",
						principalColumn: "Id",
						onDelete: ReferentialAction.Cascade);
				});

			migrationBuilder.CreateIndex(
				name: "IX_AuditEntries_ImplementationId_OccurredAt",
				table: "AuditEntries",
				columns: new[] { "ImplementationId", "OccurredAt" });

			migrationBuilder.CreateIndex(
				name: "IX_Features_ExternalReference",
				table: "Features",
				column: "ExternalReference",
				unique: true,
				filter: "\"ExternalReference\" IS NOT NULL");

			migrationBuilder.CreateIndex(
				name: "IX_Features_Key",
				table: "Features",
				column: "Key",
				unique: true);

			migrationBuilder.CreateIndex(
				name: "IX_Implementations_FeatureId_LibraryId",
				table: "Implementations",
				columns: new[] { "FeatureId", "LibraryId" },
				unique: true);

			migrationBuilder.CreateIndex(
				name: "IX_Implementations_LibraryId",
				table: "Implementations",
				column: "LibraryId");

			migrationBuilder.CreateIndex(
				name: "IX_Implementations_ManualTracking_Status",
				table: "Implementations",
				columns: new[] { "ManualTracking", "Status" });

			migrationBuilder.CreateIndex(
				name: "IX_Libraries_Key",
				table: "Libraries",
				column: "Key",
				unique: true);

			migrationBuilder.CreateIndex(
				name: "IX_PullRequests_ImplementationId_RepositoryOwner_RepositoryName_Number",
				table: "PullRequests",
				columns: new[] { "ImplementationId", "RepositoryOwner", "RepositoryName", "Number" },
				unique: true);

			migrationBuilder.CreateIndex(
				name: "IX_PullRequests_State_LastCheckedAt",
				table: "PullRequests",
				columns: new[] { "State", "LastCheckedAt" });

			migrationBuilder.CreateIndex(
				name: "IX_PullRequests_State_NextCheckAt",
				table: "PullRequests",
				columns: new[] { "State", "NextCheckAt" });

			migrationBuilder.CreateIndex(
				name: "IX_Releases_ImplementationId_ReleasedAt",
				table: "Releases",
				columns: new[] { "ImplementationId", "ReleasedAt" });

			migrationBuilder.CreateIndex(
				name: "IX_StatusEvents_ImplementationId_OccurredAt",
				table: "StatusEvents",
				columns: new[] { "ImplementationId", "OccurredAt" });

			migrationBuilder.Sql("""
                GRANT USAGE ON SCHEMA public TO tracker_public;
                REVOKE ALL ON ALL TABLES IN SCHEMA public FROM tracker_public;
                REVOKE ALL ON ALL SEQUENCES IN SCHEMA public FROM tracker_public;

                CREATE VIEW public_feature_catalog WITH (security_barrier = true) AS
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
                FROM "Features" AS feature
                LEFT JOIN "Implementations" AS implementation ON implementation."FeatureId" = feature."Id"
                LEFT JOIN "Libraries" AS library ON library."Id" = implementation."LibraryId" AND library."IsActive"
                LEFT JOIN LATERAL (
                    SELECT tracked_release."Version"
                    FROM "Releases" AS tracked_release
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
                    FROM "PullRequests" AS tracked_pull_request
                    WHERE tracked_pull_request."ImplementationId" = implementation."Id"
                ) AS pull_requests ON true
                WHERE feature."IsActive" AND feature."IsPublic";

                GRANT SELECT ON public_feature_catalog TO tracker_public;
                """);
		}

		/// <inheritdoc />
		protected override void Down(MigrationBuilder migrationBuilder)
		{
			migrationBuilder.Sql("DROP VIEW IF EXISTS public_feature_catalog;");

			migrationBuilder.DropTable(
				name: "AuditEntries");

			migrationBuilder.DropTable(
				name: "PullRequests");

			migrationBuilder.DropTable(
				name: "Releases");

			migrationBuilder.DropTable(
				name: "StatusEvents");

			migrationBuilder.DropTable(
				name: "Implementations");

			migrationBuilder.DropTable(
				name: "Features");

			migrationBuilder.DropTable(
				name: "Libraries");
		}
	}
}
