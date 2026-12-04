using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AITSYS.Discord.LibraryDevelopmentTracking.Migrations;

/// <inheritdoc />
public partial class _20261204110932_AddUnpublishedTrackerRoleGrants : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "BotDevelopersCanViewUnpublished",
            table: "GuildRoleSettings",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<bool>(
            name: "LibraryDevelopersCanViewUnpublished",
            table: "GuildRoleSettings",
            type: "boolean",
            nullable: false,
            defaultValue: false);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "BotDevelopersCanViewUnpublished",
            table: "GuildRoleSettings");

        migrationBuilder.DropColumn(
            name: "LibraryDevelopersCanViewUnpublished",
            table: "GuildRoleSettings");
    }
}
