using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AITSYS.Discord.LibraryDevelopmentTracking.Migrations;

/// <inheritdoc />
public partial class _20261204095050_AddTestBotRegistrationRequests : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "TestBotRegistrationRequests",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                GuildId = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                BotId = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                RequesterId = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                Purpose = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                Decision = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: true),
                ReviewedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                ReviewerId = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TestBotRegistrationRequests", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_TestBotRegistrationRequests_Decision_CreatedAt",
            table: "TestBotRegistrationRequests",
            columns: new[] { "Decision", "CreatedAt" });

        migrationBuilder.CreateIndex(
            name: "IX_TestBotRegistrationRequests_GuildId_BotId_RequesterId",
            table: "TestBotRegistrationRequests",
            columns: new[] { "GuildId", "BotId", "RequesterId" },
            unique: true,
            filter: "\"Decision\" IS NULL");

        migrationBuilder.CreateIndex(
            name: "IX_TestBotRegistrationRequests_RequesterId_CreatedAt",
            table: "TestBotRegistrationRequests",
            columns: new[] { "RequesterId", "CreatedAt" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "TestBotRegistrationRequests");
    }
}
