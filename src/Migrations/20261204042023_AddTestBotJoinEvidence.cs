// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AITSYS.Discord.LibraryDevelopmentTracking.Migrations;

/// <inheritdoc />
public partial class _20261204042023_AddTestBotJoinEvidence : Migration
{
	/// <inheritdoc />
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.CreateTable(
			name: "TestBotJoinEvidence",
			columns: table => new
			{
				GuildId = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
				BotId = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
				InstallerId = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
				JoinedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
			},
			constraints: table =>
			{
				table.PrimaryKey("PK_TestBotJoinEvidence", x => new { x.GuildId, x.BotId });
			});
	}

	/// <inheritdoc />
	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.DropTable(
			name: "TestBotJoinEvidence");
	}
}
