// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using AITSYS.Discord.LibraryDevelopmentTracking.Data;

using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AITSYS.Discord.LibraryDevelopmentTracking.Migrations;

[DbContext(typeof(TrackerDbContext))]
[Migration("20261202170000_RenameFeatureReferenceDocumentationKinds")]
public partial class _20261202170000_RenameFeatureReferenceDocumentationKinds : Migration
{
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.Sql("""
			UPDATE "FeatureReferences"
			SET "Kind" = CASE "Kind"
				WHEN 'ImplementationCommit' THEN 'GremlinDocumentationCommit'
				WHEN 'ImplementationPullRequest' THEN 'DocumentationPullRequest'
			END
			WHERE "Kind" IN ('ImplementationCommit', 'ImplementationPullRequest');
			""");
	}

	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.Sql("""
			UPDATE "FeatureReferences"
			SET "Kind" = CASE "Kind"
				WHEN 'GremlinDocumentationCommit' THEN 'ImplementationCommit'
				WHEN 'DocumentationPullRequest' THEN 'ImplementationPullRequest'
			END
			WHERE "Kind" IN ('GremlinDocumentationCommit', 'DocumentationPullRequest');
			""");
	}
}
