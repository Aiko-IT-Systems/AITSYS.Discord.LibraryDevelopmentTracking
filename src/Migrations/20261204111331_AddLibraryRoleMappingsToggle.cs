// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AITSYS.Discord.LibraryDevelopmentTracking.Migrations;

/// <inheritdoc />
public partial class _20261204111331_AddLibraryRoleMappingsToggle : Migration
{
	/// <inheritdoc />
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.AddColumn<bool>(
			name: "LibraryRoleMappingsEnabled",
			table: "GuildRoleSettings",
			type: "boolean",
			nullable: false,
			defaultValue: false);

		migrationBuilder.Sql("""
            UPDATE "GuildRoleSettings" SET "LibraryRoleMappingsEnabled" = TRUE
            WHERE "LibraryDeveloperRoleId" IS NOT NULL AND "LibraryRolesJson" <> jsonb_build_object()
            """);
	}

	/// <inheritdoc />
	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.DropColumn(
			name: "LibraryRoleMappingsEnabled",
			table: "GuildRoleSettings");
	}
}
