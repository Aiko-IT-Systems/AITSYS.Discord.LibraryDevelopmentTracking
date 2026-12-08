// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AITSYS.Discord.LibraryDevelopmentTracking.Migrations;

/// <inheritdoc />
public partial class _20261204035319_RemoveTestBotRegistryLabel : Migration
{
	/// <inheritdoc />
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.DropColumn(
			name: "BotName",
			table: "TestBotRegistry");
	}

	/// <inheritdoc />
	protected override void Down(MigrationBuilder migrationBuilder)
	{
		// The original labels are gone. Use a placeholder without updating row versions.
		migrationBuilder.AddColumn<string>(
			name: "BotName",
			table: "TestBotRegistry",
			type: "character varying(100)",
			maxLength: 100,
			nullable: false,
			defaultValue: "Unknown bot");

		migrationBuilder.Sql("""ALTER TABLE "TestBotRegistry" ALTER COLUMN "BotName" DROP DEFAULT;""");
	}
}
