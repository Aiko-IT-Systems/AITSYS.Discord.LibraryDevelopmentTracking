using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AITSYS.Discord.LibraryDevelopmentTracking.Migrations;

/// <inheritdoc />
public partial class _20261210064802_AddGuildActivityStartingPage : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "HideDocsTab",
            table: "GuildRoleSettings",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string>(
            name: "StartingPage",
            table: "GuildRoleSettings",
            type: "character varying(16)",
            maxLength: 16,
            nullable: false,
            defaultValue: "trackers");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "HideDocsTab",
            table: "GuildRoleSettings");

        migrationBuilder.DropColumn(
            name: "StartingPage",
            table: "GuildRoleSettings");
    }
}
