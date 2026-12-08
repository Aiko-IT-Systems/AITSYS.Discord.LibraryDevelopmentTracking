// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AITSYS.Discord.LibraryDevelopmentTracking.Migrations;

public partial class _20261203150342_UsePostgresRowVersions : Migration
{
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		// xmin is a built-in system column. Only the EF model changes for row versions.
		migrationBuilder.Sql("""
			CREATE UNIQUE INDEX "IX_Libraries_NormalizedRepositoryUrl"
			ON public."Libraries" (lower("RepositoryUrl"))
			WHERE "RepositoryUrl" IS NOT NULL AND "RepositoryUrl" <> '';
			""");
	}

	protected override void Down(MigrationBuilder migrationBuilder)
		=> migrationBuilder.Sql("""DROP INDEX public."IX_Libraries_NormalizedRepositoryUrl";""");
}
