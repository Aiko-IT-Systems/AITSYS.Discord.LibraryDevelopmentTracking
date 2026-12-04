using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AITSYS.Discord.LibraryDevelopmentTracking.Migrations;

/// <inheritdoc />
public partial class _20261204001857_AddTestBotRegistry : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "TestBotRegistry",
            columns: table => new
            {
                GuildId = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                BotId = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                BotName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                MaintainerIds = table.Column<string[]>(type: "text[]", nullable: false),
                Purpose = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                LibraryId = table.Column<Guid>(type: "uuid", nullable: true),
                UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                RetiredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TestBotRegistry", x => new { x.GuildId, x.BotId });
                table.ForeignKey(
                    name: "FK_TestBotRegistry_Libraries_LibraryId",
                    column: x => x.LibraryId,
                    principalTable: "Libraries",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "TestBotRegistryAudit",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                GuildId = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                BotId = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                ActorId = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                Action = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                OccurredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TestBotRegistryAudit", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "TestBotRegistryObservations",
            columns: table => new
            {
                GuildId = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                BotId = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                LastSeenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TestBotRegistryObservations", x => new { x.GuildId, x.BotId });
                table.ForeignKey(
                    name: "FK_TestBotRegistryObservations_TestBotRegistry_GuildId_BotId",
                    columns: x => new { x.GuildId, x.BotId },
                    principalTable: "TestBotRegistry",
                    principalColumns: new[] { "GuildId", "BotId" },
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_TestBotRegistry_LibraryId",
            table: "TestBotRegistry",
            column: "LibraryId");

        migrationBuilder.CreateIndex(
            name: "IX_TestBotRegistryAudit_GuildId_BotId_OccurredAt",
            table: "TestBotRegistryAudit",
            columns: new[] { "GuildId", "BotId", "OccurredAt" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "TestBotRegistryAudit");

        migrationBuilder.DropTable(
            name: "TestBotRegistryObservations");

        migrationBuilder.DropTable(
            name: "TestBotRegistry");
    }
}
